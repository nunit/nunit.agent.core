// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Common;
#if NETCOREAPP
using System.Runtime.Loader;
using NUnit.Engine.Internal;
#endif

namespace NUnit.Engine.Drivers
{
    /// <summary>
    /// This is the revised API, designed for use with .NET Core. It first
    /// appears in our source code in 2018. This implementation is modified
    /// to make it work under the .NET Framework as well as .NET Core. It
    /// may be used for NUnit 3.10 or higher.
    /// </summary>
#if NETFRAMEWORK
    internal class NUnitFrameworkApi2018 : MarshalByRefObject, NUnitFrameworkApi
#else
    internal class NUnitFrameworkApi2018 : NUnitFrameworkApi
#endif
    {
        private static readonly Logger log = InternalTrace.GetLogger(nameof(NUnitFrameworkApi2018));

        private const string LOAD_MESSAGE = "Method called without calling Load first. Possible error in runner.";
        private const string INVALID_FRAMEWORK_MESSAGE = "Running tests against this version of the framework using this driver is not supported. Please update NUnit.Framework to the latest version.";
        private const string FAILED_TO_LOAD_ASSEMBLY = "Failed to load assembly ";
        private const string FAILED_TO_LOAD_NUNIT = "Failed to load the NUnit Framework in the test assembly";

        private const string CONTROLLER_TYPE = "NUnit.Framework.Api.FrameworkController";

        private readonly string _driverId;

        private readonly AssemblyName _nunitRef;

        private object? _frameworkController;
        private Type? _frameworkControllerType;

#if NETCOREAPP
        private AssemblyLoadContext? _assemblyLoadContext;
        private TestAssemblyResolver? _testAssemblyResolver;
        private Assembly? _testAssembly;
        private Assembly? _frameworkAssembly;

        internal List<ResolutionStrategy>? ResolutionStrategies => _testAssemblyResolver?.ResolutionStrategies;

        /// <summary>
        /// Gets or sets whether to load the test assembly so that it can be unloaded.
        /// It has no effect if the tests have to run in a context belonging to the host.
        /// </summary>
        internal bool UseUnloadableContext { get; set; }

        /// <summary>
        /// Detaches dependency resolution and drops all references to the loaded tests, when
        /// the driver is released or reloaded. An unloadable context starts to unload, but that
        /// only finishes once nothing refers to the tests and the garbage collector has run.
        /// Any other context outlives the driver.
        /// </summary>
        /// <returns>A reference to the context being unloaded, or null if there is none</returns>
        internal WeakReference? Release()
        {
            _testAssemblyResolver?.Dispose();
            _testAssemblyResolver = null;
            _frameworkController = null;
            _frameworkControllerType = null;
            _frameworkAssembly = null;
            _testAssembly = null;

            var context = _assemblyLoadContext as UnloadableContext;
            _assemblyLoadContext = null;
            if (context is null)
                return null;

            context.Unload();
            return new WeakReference(context);
        }

        // Finds the test assembly if the host has loaded it, in whichever context. Ignores
        // copies left by an earlier driver, which may be out of date or in the course of unloading.
        private static Assembly? FindAssemblyLoadedByHost(string path, StringComparison comparison)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!assembly.IsDynamic && string.Equals(assembly.Location, path, comparison) &&
                    AssemblyLoadContext.GetLoadContext(assembly) is not UnloadableContext)
                    return assembly;
            }

            return null;
        }

        /// <summary>
        /// A context that we created and may unload
        /// </summary>
        private sealed class UnloadableContext : AssemblyLoadContext
        {
            public UnloadableContext(string name) : base(name, isCollectible: true)
            {
            }
        }
#endif

        private string? _testAssemblyPath;

        public NUnitFrameworkApi2018(string driverId, AssemblyName nunitRef)
        {
            Guard.ArgumentNotNull(driverId);
            Guard.ArgumentNotNull(nunitRef);

            _driverId = driverId;
            _nunitRef = nunitRef;
        }

        public string Load(string testAssemblyPath, IDictionary<string, object> settings)
        {
            Guard.ArgumentNotNull(testAssemblyPath);
            Guard.ArgumentNotNull(settings);
            Guard.ArgumentValid(File.Exists(testAssemblyPath), "Framework driver called with a file name that doesn't exist.", nameof(testAssemblyPath));
            log.Info($"Loading {testAssemblyPath} - see separate log file");

            _testAssemblyPath = Path.GetFullPath(testAssemblyPath);
            var idPrefix = _driverId + "-";

            bool useDefaultAssemblyLoadContext = false;
            if (settings.TryGetValue(SettingDefinitions.UseDefaultAssemblyLoadContext, out var val))
                useDefaultAssemblyLoadContext = (bool)val;

#if NETFRAMEWORK
            try
            {
                log.Debug("Creating FrameworkController");
                _frameworkController = AppDomain.CurrentDomain.CreateInstanceAndUnwrap(
                    _nunitRef.FullName,
                    CONTROLLER_TYPE,
                    false,
                    0,
                    null,
                    new object[] { _testAssemblyPath, idPrefix, settings },
                    null,
                    null).ShouldNotBeNull();
                log.Debug("Created FrameworkController");
            }
            catch (Exception ex)
            {
                log.Debug($"Got Exception {ex}");
                string msg = $"Failed to load {_nunitRef.FullName}\r\n  Codebase: {_nunitRef.CodeBase}";
                throw new Exception(msg, ex);
            }

            _frameworkControllerType = _frameworkController?.GetType();
            log.Debug($"Created FrameworkController {_frameworkControllerType?.Name}");

            var controllerAssembly = _frameworkControllerType?.Assembly?.GetName();
            log.Debug($"Controller assembly is {controllerAssembly}");
#else
            Release();
            try
            {
                var comparison = OS.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (useDefaultAssemblyLoadContext)
                {
                    // The runner explicitly chose the application host's assembly identity.
                    // A copy already loaded in a separate context does not satisfy that choice.
                    _assemblyLoadContext = AssemblyLoadContext.Default;
                    _testAssembly = _assemblyLoadContext.LoadFromAssemblyPath(_testAssemblyPath);

                    // The default context can return an assembly already loaded from a
                    // different path. Reject that package before running the wrong file.
                    if (string.IsNullOrEmpty(_testAssembly.Location) ||
                        !string.Equals(Path.GetFullPath(_testAssembly.Location), _testAssemblyPath, comparison))
                        throw new FileLoadException($"The default load context already contains '{_testAssembly.FullName}' from '{_testAssembly.Location}'. Cannot load '{_testAssemblyPath}'. Use a separate process for this assembly.");

                    log.Debug($"  Loaded into context {_assemblyLoadContext}");
                }
                else
                {
                    // Use the host's copy if it has already loaded the test assembly, in
                    // whichever context. Otherwise, a separate context allows dependencies
                    // newer than the host's.
                    _testAssembly = FindAssemblyLoadedByHost(_testAssemblyPath, comparison);

                    if (_testAssembly is not null)
                    {
                        _assemblyLoadContext = AssemblyLoadContext.GetLoadContext(_testAssembly);
                        log.Debug($"  Already loaded in context {_assemblyLoadContext}");
                    }
                    else
                    {
                        string contextName = Path.GetFileNameWithoutExtension(_testAssemblyPath);
                        _assemblyLoadContext = UseUnloadableContext
                            ? new UnloadableContext(contextName)
                            : new AssemblyLoadContext(contextName);
                        _testAssembly = _assemblyLoadContext.LoadFromAssemblyPath(_testAssemblyPath);
                        log.Debug($"  Loaded into new context {_assemblyLoadContext}");
                    }
                }

                _testAssemblyResolver = new TestAssemblyResolver(_assemblyLoadContext.ShouldNotBeNull(), testAssemblyPath);
            }
            catch (Exception e)
            {
                var msg = $"Failed to load test assembly {testAssemblyPath}";
                log.Error(msg);
                throw new NUnitEngineException(msg, e);
            }
            log.Debug($"Loaded {testAssemblyPath}");

            try
            {
                _frameworkAssembly = LoadAssembly(_nunitRef);
            }
            catch (Exception e)
            {
                log.Error($"{FAILED_TO_LOAD_NUNIT}\r\n{e}");
                throw new NUnitEngineException(FAILED_TO_LOAD_NUNIT, e);
            }
            log.Debug("Loaded nunit.framework");

            _frameworkController = CreateInstance(CONTROLLER_TYPE, _testAssembly, idPrefix, settings);
            if (_frameworkController is null)
            {
                log.Error(INVALID_FRAMEWORK_MESSAGE);
                throw new NUnitEngineException(INVALID_FRAMEWORK_MESSAGE);
            }
#endif

            _frameworkControllerType = _frameworkController?.GetType();
            log.Debug($"Created FrameworkController {_frameworkControllerType?.Name}");

            log.Debug($"Loaded {testAssemblyPath}");
            return (string)ExecuteMethod(LOAD_METHOD);
        }

        public int CountTestCases(string filter)
        {
            CheckLoadWasCalled();
            object? count = ExecuteMethod(COUNT_METHOD, filter);
            return count is not null ? (int)count : 0;
        }

        public string Run(ITestEventListener? listener, string filter)
        {
            CheckLoadWasCalled();
            log.Info("Running {0} - see separate log file", Path.GetFileName(_testAssemblyPath.ShouldNotBeNull()));
            Action<string>? callback = listener is not null ? listener.OnTestEvent : null;
            return (string)ExecuteMethod(RUN_METHOD, [typeof(Action<string>), typeof(string)], callback, filter);
        }

        public void RunAsync(Action<string>? callback, string filter)
        {
            CheckLoadWasCalled();
            log.Info("Running {0} - see separate log file", Path.GetFileName(_testAssemblyPath.ShouldNotBeNull()));
            ExecuteMethod(RUN_ASYNC_METHOD, [typeof(Action<string>), typeof(string)], callback, filter);
        }

        /// <summary>
        /// Requests a stop using the signature supported by the loaded framework.
        /// </summary>
        /// <param name="force">Whether to request the legacy framework's forced stop.</param>
        /// <remarks>
        /// Current frameworks expose a parameterless cooperative stop. Forced process
        /// termination is the engine's responsibility when that API is in use.
        /// Both framework stop methods return void, unlike the result-producing APIs.
        /// </remarks>
        public void StopRun(bool force)
        {
            CheckLoadWasCalled();
            var controllerType = _frameworkControllerType.ShouldNotBeNull();
            var method = controllerType.GetMethod(STOP_RUN_METHOD, Type.EmptyTypes);
            if (method is not null)
            {
                if (force)
                    throw new NotSupportedException("This framework supports cooperative stop only. The engine must terminate the agent process to force a stop.");

                method.Invoke(_frameworkController, null);
                return;
            }

            method = controllerType.GetMethod(STOP_RUN_METHOD, [typeof(bool)]);
            if (method is null)
                throw new NUnitEngineException(INVALID_FRAMEWORK_MESSAGE);

            method.Invoke(_frameworkController, [force]);
        }

        public string Explore(string filter)
        {
            CheckLoadWasCalled();
            log.Info("Exploring {0} - see separate log file", Path.GetFileName(_testAssemblyPath.ShouldNotBeNull()));
            return (string)ExecuteMethod(EXPLORE_METHOD, filter);
        }

        private void CheckLoadWasCalled()
        {
            if (_frameworkController is null)
                throw new InvalidOperationException(LOAD_MESSAGE);
        }

#if NETCOREAPP
        private object CreateInstance(string typeName, params object?[]? args)
        {
            var type = _frameworkAssembly.ShouldNotBeNull().GetType(typeName, throwOnError: true)!;
            return Activator.CreateInstance(type, args)!;
        }

        private Assembly LoadAssembly(string assemblyPath)
        {
            Assembly assembly;

            try
            {
                assembly = _assemblyLoadContext?.LoadFromAssemblyPath(assemblyPath)!;
                if (assembly is null)
                    throw new Exception("LoadFromAssemblyPath returned null");
            }
            catch (Exception e)
            {
                var msg = string.Format(FAILED_TO_LOAD_ASSEMBLY + assemblyPath);
                log.Error(msg);
                throw new NUnitEngineException(msg, e);
            }

            log.Debug($"Loaded {assemblyPath}");
            return assembly;
        }

        private Assembly LoadAssembly(AssemblyName assemblyName)
        {
            Assembly assembly;

            try
            {
                assembly = _assemblyLoadContext?.LoadFromAssemblyName(assemblyName)!;
                if (assembly is null)
                    throw new Exception("LoadFromAssemblyName returned null");
            }
            catch (Exception e)
            {
                log.Error($"{FAILED_TO_LOAD_ASSEMBLY}\r\n{e}");
                throw new NUnitEngineException(FAILED_TO_LOAD_NUNIT, e);
            }

            log.Debug($"Loaded {assemblyName.FullName}");
            return assembly;
        }
#endif

        // API methods with no overloads
        private static readonly string LOAD_METHOD = "LoadTests";
        private static readonly string EXPLORE_METHOD = "ExploreTests";
        private static readonly string COUNT_METHOD = "CountTests";
        private static readonly string STOP_RUN_METHOD = "StopRun";

        // Execute methods with no overloads
        private object ExecuteMethod(string methodName, params object?[] args)
        {
            log.Debug($"Calling API method {methodName} with args {string.Join("+", args)}");
            var method = _frameworkControllerType.ShouldNotBeNull().GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
            return ExecuteMethod(method, args);
        }

        // API methods with overloads
        private static readonly string RUN_METHOD = "RunTests";
        // Framework RunAsync method is not public
        private static readonly string RUN_ASYNC_METHOD = "RunTests";

        // Execute overloaded methods specifying argument types
        private object ExecuteMethod(string methodName, Type[] ptypes, params object?[] args)
        {
            log.Debug($"Calling API method {methodName} with arg types {string.Join<Type>("+", ptypes)}");
            var method = _frameworkControllerType.ShouldNotBeNull().GetMethod(methodName, ptypes);
            return ExecuteMethod(method, args);
        }

        private object ExecuteMethod(MethodInfo? method, params object?[] args)
        {
            if (method is null)
                throw new NUnitEngineException(INVALID_FRAMEWORK_MESSAGE);

            log.Debug($"Executing {method.DeclaringType}.{method.Name}");

#if NETFRAMEWORK
            return method.Invoke(_frameworkController, args).ShouldNotBeNull();
#else
            //using (_assemblyLoadContext.ShouldNotBeNull().EnterContextualReflection())
            //{
            return method.Invoke(_frameworkController, args).ShouldNotBeNull();
            //}
#endif
        }

#if NETFRAMEWORK
        public override object InitializeLifetimeService()
        {
            return null!;
        }
#endif
    }
}
