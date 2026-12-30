// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Common;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;

namespace NUnit.Engine.Drivers
{
    /// <summary>
    /// Finds the driver factories provided by extensions.
    /// </summary>
    internal static class DriverExtensions
    {
        private const string NUGET_PACKAGE_PREFIX = "NUnit.Extension.";
        private const string CHOCOLATEY_PACKAGE_PREFIX = "nunit-extension-";
        private const string CHOCOLATEY_MARKER = "VERIFICATION.txt";

        private static readonly Logger log = InternalTrace.GetLogger(typeof(DriverExtensions));

        private static readonly Assembly THIS_ASSEMBLY = typeof(DriverExtensions).Assembly;

        /// <summary>
        /// Gets the driver factories provided by extensions, using the settings of
        /// the package being loaded. Nothing is kept between calls: in-process agents
        /// share the host's process, where each run may have different settings.
        /// </summary>
        /// <param name="settings">The settings of the package being loaded</param>
        public static IEnumerable<IDriverFactory> GetFactories(PackageSettings settings) =>
            FindSafely(() => FindDriverFactories(THIS_ASSEMBLY, settings));

        /// <summary>
        /// Find the driver factories provided by extensions, searching from
        /// the directory of the starting assembly up to the root, and then in
        /// any extension directories the settings name. Extensions named in the
        /// settings are enabled or disabled before the factories are created.
        /// </summary>
        /// <param name="startAssembly">The assembly whose directory starts the search</param>
        /// <param name="settings">The settings of the package being loaded</param>
        internal static IDriverFactory[] FindDriverFactories(Assembly startAssembly, PackageSettings settings)
        {
            var extensionManager = CreateExtensionManager(startAssembly);

            try
            {
                extensionManager.FindExtensionPoints(THIS_ASSEMBLY);
                extensionManager.FindExtensionAssemblies(startAssembly);
                foreach (var directory in settings.GetExtensionDirectories())
                {
                    log.Info($"Searching extension directory {directory}");
                    extensionManager.FindExtensionAssemblies(directory);
                }

                extensionManager.InstallExtensions();

                foreach (var typeName in settings.GetEnabledExtensions())
                    extensionManager.EnableExtension(typeName, true);
                foreach (var typeName in settings.GetDisabledExtensions())
                    extensionManager.EnableExtension(typeName, false);

                var factories = extensionManager.GetExtensions<IDriverFactory>().ToArray();
                foreach (var factory in factories)
                    log.Info($"Found driver factory extension {factory.GetType().FullName}");

                return factories;
            }
            finally
            {
                // Release the files examined while searching
                extensionManager.Dispose();
            }
        }

        /// <summary>
        /// Create the manager that finds drivers. Their HostVersion is compared with
        /// the version of nunit.agent.core, which loads and calls them, and not with
        /// that of the program running the agent, which may be any runner in process.
        /// </summary>
        /// <param name="startAssembly">The assembly whose directory starts the search</param>
        internal static ExtensionManager CreateExtensionManager(Assembly startAssembly) =>
            new ExtensionManager
            {
                PackagePrefixes = [GetPackagePrefix(AssemblyHelper.GetDirectoryName(startAssembly))],
                HostAssembly = THIS_ASSEMBLY
            };

        /// <summary>
        /// Run a search for driver factories, finding none if it fails. A broken
        /// extension package then costs only the frameworks extensions support,
        /// and the agent can still run NUnit 3 and 4 tests.
        /// </summary>
        /// <param name="search">The search to run</param>
        internal static IDriverFactory[] FindSafely(Func<IDriverFactory[]> search)
        {
            try
            {
                return search();
            }
#pragma warning disable CA1031 // Any failure leaves the agent without driver extensions
            catch (Exception ex)
#pragma warning restore CA1031
            {
                log.Error($"Unable to find driver factory extensions: {ex}");
                return Array.Empty<IDriverFactory>();
            }
        }

        /// <summary>
        /// Get the prefix of extension package names. Chocolatey packages
        /// have a VERIFICATION.txt file, which is in the agent's own directory
        /// or, for agents in a subdirectory of tools, in its parent.
        /// </summary>
        /// <param name="directory">The directory holding the agent's assemblies</param>
        internal static string GetPackagePrefix(string directory)
        {
            var parent = Path.GetDirectoryName(directory);

            bool isChocolatey = File.Exists(Path.Combine(directory, CHOCOLATEY_MARKER))
                || (parent is not null && File.Exists(Path.Combine(parent, CHOCOLATEY_MARKER)));

            return isChocolatey ? CHOCOLATEY_PACKAGE_PREFIX : NUGET_PACKAGE_PREFIX;
        }
    }
}
