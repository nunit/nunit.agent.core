// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Common;
using NUnit.Engine.Drivers;
using NUnit.Engine.Extensibility;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
#if NETCOREAPP
using System.Runtime.CompilerServices;
#endif
using System.Threading;
#if NETCOREAPP
using System.Threading.Tasks;
#endif
using System.Xml;
//using static NUnit.Engine.Drivers.NUnitFrameworkDriver;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// TestAgentRunner is the abstract base for runners used by agents, which
    /// deal directly with a framework driver. It loads and runs tests in a single
    /// assembly, creating an <see cref="IFrameworkDriver"/> to do so.
    /// </summary>
    internal abstract class TestAgentRunner : ITestEngineRunner
    {
        private readonly Logger log = InternalTrace.GetLogger(typeof(TestAgentRunner));

        private readonly ProvidedPathsAssemblyResolver? _assemblyResolver;

        private IFrameworkDriver? _driver;

        // A stop may be requested on another thread at any point in a run
        private readonly object _stopLock = new object();
        private RunState? _currentRun;
        private int _stopsInProgress;

        /// <summary>
        /// How long a run waits for a stop of an earlier run to finish, in milliseconds
        /// </summary>
        internal int EarlierStopTimeout { get; set; } = 5000;

        private static SettingDefinition[] _frameworkSettingDefinitions = [
            SettingDefinitions.DefaultTimeout,
            SettingDefinitions.DefaultCulture,
            SettingDefinitions.DefaultUICulture,
            SettingDefinitions.DebugTests,
            SettingDefinitions.InternalTraceLevel,
            SettingDefinitions.InternalTraceWriter,
            SettingDefinitions.LOAD,
            SettingDefinitions.NumberOfTestWorkers,
            SettingDefinitions.PauseBeforeRun,
            SettingDefinitions.RandomSeed,
            SettingDefinitions.StopOnError,
            SettingDefinitions.ThrowOnEachFailureUnderDebugger,
            SettingDefinitions.SynchronousEvents,
            SettingDefinitions.DefaultTestNamePattern,
            SettingDefinitions.TestParameters,
            SettingDefinitions.TestParametersDictionary,
            SettingDefinitions.RunOnMainThread,
            new SettingDefinition<bool>(SettingDefinitions.UseDefaultAssemblyLoadContext, false),
            SettingDefinitions.WorkDirectory
        ];

#if NETCOREAPP
        // How long to wait for a test assembly to be released, in milliseconds.
        // It normally takes a few, but never happens if something still refers to it.
        private const int UNLOAD_TIMEOUT = 500;

        // The context being unloaded, if any
        private WeakReference? _unloadingContext;

        /// <summary>
        /// Gets or sets whether the test assembly is released when it's unloaded
        /// </summary>
        protected bool UnloadTestAssembly { get; set; }
#endif

        protected AppDomain? TestDomain { get; set; }

        // Used to inject DriverService for testing
        protected IDriverService? DriverService { get; set; }

        /// <summary>
        /// The TestPackage for which this is the runner
        /// </summary>
        protected TestPackage TestPackage { get; }

        /// <summary>
        /// The result of the last call to Load
        /// </summary>
        protected TestEngineResult? LoadResult { get; set; }

        /// <summary>
        /// Gets an indicator of whether the package has been loaded.
        /// </summary>
        public bool IsPackageLoaded
        {
            get { return LoadResult is not null; }
        }

        public TestAgentRunner(TestPackage package)
        {
            Guard.ArgumentNotNull(package);
            var assemblyPackages = package.Select(p => !p.HasSubPackages);
            Guard.ArgumentValid(assemblyPackages.Count == 1, "TestAgentRunner requires a package with a single assembly", nameof(package));

            TestPackage = package;

            // Bypass the resolver if not in the default AppDomain. This prevents trying to use the resolver within
            // NUnit's own automated tests (in a test AppDomain) which does not make sense anyway.
            if (AppDomain.CurrentDomain.IsDefaultAppDomain())
            {
                _assemblyResolver = new ProvidedPathsAssemblyResolver();
                _assemblyResolver.Install();
            }
        }

        /// <summary>
        /// Explores a previously loaded TestPackage and returns information
        /// about the tests found.
        /// </summary>
        /// <param name="filter">The TestFilter to be used to select tests</param>
        /// <returns>
        /// A TestEngineResult.
        /// </returns>
        public TestEngineResult Explore(TestFilter filter)
        {
            try
            {
                var result = new TestEngineResult(GetLoadedDriver().Explore(filter.Text));

#if NETCOREAPP
                if (TestPackage.Settings.HasSetting(SettingDefinitions.ListResolutionStats))
                    InsertResolutionStatistics(result.Xml);
#endif

                return result;
            }
            catch (Exception ex) when (!(ex is NUnitEngineException))
            {
                throw new NUnitEngineException("An exception occurred in the driver while exploring tests.", ex);
            }
        }

        /// <summary>
        /// Load a TestPackage for exploration or execution
        /// </summary>
        /// <returns>A TestEngineResult.</returns>
        public virtual TestEngineResult Load()
        {
            Guard.OperationValid(TestDomain is not null, "TestDomain is not set");

            var result = new TestEngineResult();

            // The TestAgentRunner constructor guarantees that TestPackage has
            // only a single assembly.
            var assemblyPackage = TestPackage.Select(p => !p.HasSubPackages).First();

            var testFile = assemblyPackage.FullName!; // We know it's an assembly
            var packageSettings = assemblyPackage.Settings;

            if (DriverService is null)
                DriverService = new DriverService(packageSettings);

            string? targetFramework = packageSettings.GetValueOrDefault(SettingDefinitions.ImageTargetFrameworkName);
            bool skipNonTestAssemblies = packageSettings.GetValueOrDefault(SettingDefinitions.SkipNonTestAssemblies);

            if (_assemblyResolver is not null && !TestDomain.IsDefaultAppDomain()
                && packageSettings.GetValueOrDefault(SettingDefinitions.ImageRequiresDefaultAppDomainAssemblyResolver))
            {
                // It's OK to do this in the loop because the Add method
                // checks to see if the path is already present.
                _assemblyResolver.AddPathFromFile(testFile);
            }

#if NETCOREAPP
            ClearLoadedDriver();
            WaitForUnload();
#endif
            _driver = DriverService.GetDriver(TestDomain, assemblyPackage, testFile, targetFramework, skipNonTestAssemblies);
#if NETCOREAPP
            if (_driver is NUnitFrameworkDriver frameworkDriver)
                frameworkDriver.UseUnloadableContext = UnloadTestAssembly;
#endif
            var settingsDictionary = new Dictionary<string, object>();

            foreach (var settingDefinition in _frameworkSettingDefinitions)
            {
                string key = settingDefinition.Name;
                if (packageSettings.HasSetting(key))
                    settingsDictionary.Add(
                        key, packageSettings.GetSetting(key));
            }

            try
            {
                LoadResult = new TestEngineResult(_driver.Load(testFile, settingsDictionary));

#if NETCOREAPP
                if (TestPackage.Settings.HasSetting(SettingDefinitions.ListResolutionStats))
                    InsertResolutionStatistics(LoadResult.Xml);
#endif

                return LoadResult;
            }
            catch (Exception ex)
            {
#if NETCOREAPP
                ClearLoadedDriver();
#endif
                if (ex is NUnitEngineException)
                    throw;
                throw new NUnitEngineException("An exception occurred in the driver while loading tests.", ex);
            }
        }

        public virtual void Unload()
        {
#if NETCOREAPP
            ClearLoadedDriver();
            WaitForUnload();
#endif
        }

#if NETCOREAPP
        // Callers can expect the test assembly to be free once it's unloaded, but the
        // runtime only does that after garbage collection, so make it happen now.
        private void WaitForUnload()
        {
            var context = _unloadingContext;
            _unloadingContext = null;
            if (context is null)
                return;

            // Use another thread, since finalizers in the tests may not finish
            var unloading = Task.Run(() =>
            {
                var waitTime = Stopwatch.StartNew();
                while (context.IsAlive && waitTime.ElapsedMilliseconds < UNLOAD_TIMEOUT)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    if (context.IsAlive)
                        Thread.Sleep(1);
                }
            });

            unloading.Wait(UNLOAD_TIMEOUT);
            if (context.IsAlive)
                log.Warning($"{TestPackage.Select(p => !p.HasSubPackages).First().FullName} is still in use after unloading it. The file may stay locked until this process exits.");
        }
#endif

        /// <summary>
        /// Clear the driver and its load result after the execution context is unloaded.
        /// A later operation can then load a driver in a new context.
        /// </summary>
#if NETCOREAPP
        [MethodImpl(MethodImplOptions.NoInlining)] // So that our caller has no reference to the driver
#endif
        protected void ClearLoadedDriver()
        {
#if NETCOREAPP
            if (_driver is NUnitFrameworkDriver frameworkDriver)
                _unloadingContext = frameworkDriver.Release() ?? _unloadingContext;
#endif
            _driver = null;
            LoadResult = null;
        }

        public TestEngineResult Reload() => Load();

        /// <summary>
        /// Count the test cases that would be run under
        /// the specified filter.
        /// </summary>
        /// <param name="filter">A TestFilter</param>
        /// <returns>The count of test cases</returns>
        public int CountTestCases(TestFilter filter)
        {
            try
            {
                return GetLoadedDriver().CountTestCases(filter.Text);
            }
            catch (Exception ex) when (!(ex is NUnitEngineException))
            {
                throw new NUnitEngineException("An exception occurred in the driver while counting test cases.", ex);
            }
        }

        /// <summary>
        /// Run the tests in the loaded TestPackage.
        /// </summary>
        /// <param name="listener">An ITestEventHandler to receive events</param>
        /// <param name="filter">A TestFilter used to select tests</param>
        /// <returns>
        /// A TestEngineResult giving the result of the test execution
        /// </returns>
        public TestEngineResult Run(ITestEventListener? listener, TestFilter filter)
        {
            BeginRun();
            var run = _currentRun.ShouldNotBeNull();

            try
            {
                log.Debug($"Running");
                WaitForEarlierStops();
                var driver = GetLoadedDriver();

                // If the tests can't be run, the driver reports the reason
                if (IsStopPending && LoadResult?.Xml.GetAttribute("runstate") != "NotRunnable")
                {
                    log.Info("Run was stopped before any tests started");
                    return CreateCancelledResult();
                }

                var result = new TestEngineResult(driver.Run(new RunListener(this, run, listener), filter.Text));

#if NETCOREAPP
                if (TestPackage.Settings.HasSetting(SettingDefinitions.ListResolutionStats))
                    InsertResolutionStatistics(result.Xml);
#endif

                return result;
            }
            catch (Exception ex) when (!(ex is NUnitEngineException))
            {
                string msg = "An exception occurred in the driver while running tests.";
                log.Error(msg, ex);
                throw new NUnitEngineException(msg, ex);
            }
            finally
            {
                lock (_stopLock)
                    _currentRun = null;
            }
        }

        public AsyncTestEngineResult RunAsync(ITestEventListener? listener, TestFilter filter)
        {
            BeginRun();

            var testRun = new AsyncTestEngineResult();

            using (var worker = new BackgroundWorker())
            {
                worker.DoWork += (s, ea) =>
                {
                    var result = Run(listener, filter);
                    testRun.SetResult(result);
                };
                worker.RunWorkerAsync();
            }

            return testRun;
        }

        /// <summary>
        /// Note that a run is beginning, so that a stop requested from now on is remembered.
        /// Run does this itself. It's only necessary to call this method first if Run will
        /// be called on another thread.
        /// </summary>
        internal void BeginRun()
        {
            lock (_stopLock)
                _currentRun ??= new RunState();
        }

        /// <summary>
        /// Request the current test run to stop. If no tests are running,
        /// the call is ignored.
        /// </summary>
        public void RequestStop() => StopRun(false);

        /// <summary>
        /// Force the current test run to stop, killing threads or processes if necessary.
        /// If no tests are running, the call is ignored.
        /// </summary>
        public void ForcedStop() => StopRun(true);

        /// <summary>
        /// True if a stop has been requested, but can't be passed on until the tests have started
        /// </summary>
        internal bool IsStopPending
        {
            get
            {
                lock (_stopLock)
                    return _currentRun?.StopIsPending == true;
            }
        }

        private void StopRun(bool force)
        {
            RunState run;
            lock (_stopLock)
            {
                if (_currentRun is null)
                    return;

                run = _currentRun;

                // The tests may still be loading. Even after that, frameworks ignore
                // a stop until they have started the run, so wait for the first event.
                if (!run.TestsHaveStarted)
                {
                    run.StopIsPending = true;
                    run.ForceIsPending |= force;
                    return;
                }
            }

            StopDriver(run, force);
        }

        // Does nothing if the run is over, since the driver may be in use for another one.
        // The call isn't made under the lock, so the run can end while it's in progress.
        private void StopDriver(RunState run, bool force)
        {
            lock (_stopLock)
            {
                if (run != _currentRun)
                    return;

                _stopsInProgress++;
            }

            try
            {
                if (force)
                    _driver?.ForcedStop();
                else
                    _driver?.RequestStop();
            }
            finally
            {
                lock (_stopLock)
                {
                    _stopsInProgress--;
                    Monitor.PulseAll(_stopLock);
                }
            }
        }

        // A stop meant for an earlier run may still be in progress. If it doesn't
        // end, fail this run, since the stop could reach it through the driver.
        private void WaitForEarlierStops()
        {
            var waitTime = Stopwatch.StartNew();
            lock (_stopLock)
            {
                while (_stopsInProgress > 0)
                {
                    int remaining = EarlierStopTimeout - (int)waitTime.ElapsedMilliseconds;
                    if (remaining <= 0)
                    {
                        const string msg = "The tests can't be run because an earlier run is still being stopped.";
                        log.Error(msg);
                        throw new NUnitEngineException(msg);
                    }

                    Monitor.Wait(_stopLock, remaining);
                }
            }
        }

        private void OnTestEvent(RunState run)
        {
            if (run.TestsHaveStarted)
                return;

            lock (_stopLock)
            {
                if (run.TestsHaveStarted)
                    return;

                run.TestsHaveStarted = true;
                if (!run.StopIsPending)
                    return;
            }

            // The framework may be waiting for us to handle the event, so don't stop it on this thread
            ThreadPool.QueueUserWorkItem(_ => SendPendingStop(run));
        }

        private void SendPendingStop(RunState run)
        {
            // Nobody is waiting for this call, so an exception here would end the process
            try
            {
                try
                {
                    StopDriver(run, run.ForceIsPending);
                }
                catch (NotSupportedException) when (run.ForceIsPending)
                {
                    log.Warning("The framework doesn't support a forced stop, so it's being asked to stop instead");
                    StopDriver(run, false);
                }
            }
            catch (Exception ex)
            {
                log.Error("Failed to stop the run. {0}", ExceptionHelper.BuildMessageAndStackTrace(ex));
            }
        }

        // The result for an assembly that was loaded but not run
        private TestEngineResult CreateCancelledResult()
        {
            var loaded = LoadResult.ShouldNotBeNull().Xml;
            var suite = XmlHelper.CreateTopLevelElement("test-suite");
            suite.AddAttribute("type", "Assembly");
            foreach (string name in new[] { "id", "name", "fullname", "runstate", "testcasecount" })
                suite.AddAttribute(name, loaded.GetAttribute(name) ?? string.Empty);
            suite.AddAttribute("result", "Failed");
            suite.AddAttribute("label", "Cancelled");
            foreach (string name in new[] { "total", "passed", "failed", "warnings", "inconclusive", "skipped", "asserts" })
                suite.AddAttribute(name, "0");
            suite.AddElement("failure").AddElementWithCDataSection("message", "The run was stopped before any tests started.");

            return new TestEngineResult(suite);
        }

        /// <summary>
        /// What we know about stopping one run, kept apart so that it can't affect the next one
        /// </summary>
        private class RunState
        {
            public volatile bool TestsHaveStarted;
            public bool StopIsPending;
            public bool ForceIsPending;
        }

        /// <summary>
        /// Passes on the events of a run, letting us know when the tests have started
        /// </summary>
        private class RunListener : MarshalByRefObject, ITestEventListener
        {
            private readonly TestAgentRunner _runner;
            private readonly RunState _run;
            private readonly ITestEventListener? _listener;

            public RunListener(TestAgentRunner runner, RunState run, ITestEventListener? listener)
            {
                _runner = runner;
                _run = run;
                _listener = listener;
            }

            public void OnTestEvent(string report)
            {
                _listener?.OnTestEvent(report);
                _runner.OnTestEvent(_run);
            }

#if NETFRAMEWORK
            public override object InitializeLifetimeService() => null!;
#endif
        }

        private IFrameworkDriver GetLoadedDriver()
        {
            if (!IsPackageLoaded)
                LoadResult = Load();

            return _driver.ShouldNotBeNull();
        }

#if NETCOREAPP3_1_OR_GREATER
        private void InsertResolutionStatistics(XmlNode resultNode)
        {
            log.Debug("Inserting ResolutionStatistics");
            var doc = resultNode.OwnerDocument;
            if (doc is null)
                return;

            log.Debug("Creating resolver-stats element");
            XmlNode resolverStatistics = doc.CreateElement("resolver-stats");
            resultNode.InsertAfter(resolverStatistics, null);
            log.Debug("Inserted resolver-stats element");

            var nunitDriver = _driver as NUnitFrameworkDriver;
            foreach (var strategy in nunitDriver?.ResolutionStrategies!)
            {
                log.Debug($"Processing stats for {strategy.Name}");
                XmlNode resolver = doc.CreateElement("resolver");
                log.Debug("  Created resolver element");
                resolver.AddAttribute("name", strategy.Name);
                resolver.AddAttribute("calls", strategy.Calls.ToString());
                resolver.AddAttribute("resolved", strategy.Resolved.ToString());
                resolverStatistics.AppendChild(resolver);
                log.Debug("  Appended resolver element");
            }
        }
#endif

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected bool _disposed = false;

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                    Unload();

                _disposed = true;
            }
        }
    }
}
