// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Common;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;
using TestCentric.Metadata;

namespace NUnit.Engine.Drivers
{
    /// <summary>
    /// The DriverService provides drivers able to load and run tests
    /// using various frameworks.
    /// </summary>
    internal class DriverService : IDriverService
    {
        private static readonly Logger log = InternalTrace.GetLogger("DriverService");

        private static readonly char[] CommaSeparator = [','];

        private readonly List<IDriverFactory> _factories = new List<IDriverFactory>();

        /// <summary>
        /// Construct a DriverService using the driver factories provided by
        /// extensions, which are found using the settings of the package.
        /// </summary>
        /// <param name="settings">The settings of the package being loaded, which may name
        /// extension directories and extensions to enable or disable</param>
        public DriverService(PackageSettings settings)
            : this(DriverExtensions.GetFactories(settings))
        {
        }

        /// <summary>
        /// Construct a DriverService using factories provided by extensions,
        /// which are tried in order before the built-in NUnit 3 and 4 factory.
        /// </summary>
        /// <param name="extensionFactories">Driver factories provided by extensions</param>
        public DriverService(IEnumerable<IDriverFactory> extensionFactories)
        {
            _factories.AddRange(extensionFactories);
            _factories.Add(new NUnit3DriverFactory());
        }

        /// <summary>
        /// Get a driver suitable for use with a particular test assembly.
        /// </summary>
        /// <param name="domain">The application domain to use for the tests</param>
        /// <param name="assemblyPath">The full path to the test assembly</param>
        /// <param name="targetFramework">The value of any TargetFrameworkAttribute on the assembly, or null</param>
        /// <param name="skipNonTestAssemblies">True if non-test assemblies should simply be skipped rather than reporting an error</param>
        public IFrameworkDriver GetDriver(AppDomain domain, TestPackage package, string assemblyPath, string? targetFramework, bool skipNonTestAssemblies)
        {
            string InternalErrorMessage(string message) =>
                $"Internal Error: {message} {assemblyPath}";

            Guard.ArgumentValid(File.Exists(assemblyPath), InternalErrorMessage("File not found"), nameof(assemblyPath));
            Guard.ArgumentValid(PathUtils.IsAssemblyFileType(assemblyPath), InternalErrorMessage("Not an assembly type"), nameof(assemblyPath));

            log.Debug("Looking for a driver");
            using (var assemblyDef = AssemblyDefinition.ReadAssembly(assemblyPath))
            {
                if (skipNonTestAssemblies)
                {
                    // TODO: We should not get here since the engine should have eliminated any
                    // such assemblies. Double-check for now but remove before the next release.
                    foreach (var attr in assemblyDef.CustomAttributes)
                        if (attr.AttributeType.FullName == "NUnit.Framework.NonTestAssemblyAttribute")
                            throw new InvalidOperationException(InternalErrorMessage("Assembly should have been skipped"));
                }

                foreach (var factory in _factories)
                {
                    log.Debug($"Trying {factory.GetType().Name}");

                    foreach (var cecilRef in assemblyDef.MainModule.AssemblyReferences)
                    {
                        var assemblyName = new AssemblyName(cecilRef.FullName);
                        if (factory.IsSupportedTestFramework(assemblyName))
                        {
#if NETFRAMEWORK
                            return factory.GetDriver(domain, package.ID, assemblyName);
#else
                            return factory.GetDriver(package.ID, assemblyName);
#endif
                        }
                    }
                }
            }

            return new InvalidAssemblyFrameworkDriver(assemblyPath, package.ID,
                $"No suitable test driver has not been found for {assemblyPath}");
        }
    }
}
