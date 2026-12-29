// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Common;
using NUnit.Engine.Drivers;
using NUnit.Engine.Extensibility;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
        private bool _isRunning;
        private bool _testsHaveStarted;
        private bool _stopIsPending;
        private bool _forceIsPending;

        private static SettingDefinition[] _frameworkSettingDefinitions = [
            SettingDefinitions.DefaultTimeout,
            SettingDefinitions.DefaultCulture,
            SettingDefinitions.DefaultUICulture,
            SettingDefinitions.InternalTraceWriter,
            SettingDefinitions.LOAD,
            SettingDefinitions.NumberOfTestWorkers,
            SettingDefinitions.RandomSeed,
            SettingDefinitions.StopOnError,
            SettingDefinitions.ThrowOnEachFailureUnderDebugger,
            SettingDefinitions.SynchronousEvents,
            SettingDefinitions.DefaultTestNamePattern,
            SettingDefinitions.TestParameters,
            SettingDefinitions.TestParametersDictionary,
            SettingDefinitions.RunOnMainThread
        ];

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
#endif
            _driver = DriverService.GetDriver(TestDomain, assemblyPackage, testFile, targetFramework, skipNonTestAssemblies);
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
#endif
        }

        /// <summary>
        /// Clear the driver and its load result after the execution context is unloaded.
        /// A later operation can then load a driver in a new context.
        /// </summary>
        protected void ClearLoadedDriver()
        {
#if NETCOREAPP
            if (_driver is NUnitFrameworkDriver frameworkDriver)
                frameworkDriver.ReleaseAssemblyResolver();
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

            try
            {
                log.Debug($"Running");
                var driver = GetLoadedDriver();

                bool stopIsPending;
                lock (_stopLock)
                    stopIsPending = _stopIsPending;

                // If the tests can't be run, the driver reports the reason
                if (stopIsPending && LoadResult?.Xml.GetAttribute("runstate") != "NotRunnable")
                {
                    log.Info("Run was stopped before any tests started");
                    return CreateCancelledResult();
                }

                var result = new TestEngineResult(driver.Run(new RunListener(this, listener), filter.Text));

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
                    _isRunning = false;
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
            {
                if (_isRunning)
                    return;

                _isRunning = true;
                _testsHaveStarted = _stopIsPending = _forceIsPending = false;
            }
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

        private void StopRun(bool force)
        {
            lock (_stopLock)
            {
                if (!_isRunning)
                    return;

                // The tests may still be loading. Even after that, frameworks ignore
                // a stop until they have started the run, so wait for the first event.
                if (!_testsHaveStarted)
                {
                    _stopIsPending = true;
                    _forceIsPending |= force;
                    return;
                }
            }

            StopDriver(force);
        }

        private void StopDriver(bool force)
        {
            if (force)
                _driver?.ForcedStop();
            else
                _driver?.RequestStop();
        }

        private void OnTestEvent()
        {
            if (_testsHaveStarted)
                return;

            lock (_stopLock)
            {
                if (_testsHaveStarted)
                    return;

                _testsHaveStarted = true;
                if (!_stopIsPending)
                    return;
            }

            // The framework may be waiting for us to handle the event, so don't stop it on this thread
            ThreadPool.QueueUserWorkItem(_ => SendPendingStop());
        }

        private void SendPendingStop()
        {
            // Nobody is waiting for this call, so an exception here would end the process
            try
            {
                try
                {
                    StopDriver(_forceIsPending);
                }
                catch (NotSupportedException) when (_forceIsPending)
                {
                    log.Warning("The framework doesn't support a forced stop, so it's being asked to stop instead");
                    StopDriver(false);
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
        /// Passes on the events of a run, letting us know when the tests have started
        /// </summary>
        private class RunListener : MarshalByRefObject, ITestEventListener
        {
            private readonly TestAgentRunner _runner;
            private readonly ITestEventListener? _listener;

            public RunListener(TestAgentRunner runner, ITestEventListener? listener)
            {
                _runner = runner;
                _listener = listener;
            }

            public void OnTestEvent(string report)
            {
                _listener?.OnTestEvent(report);
                _runner.OnTestEvent();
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
