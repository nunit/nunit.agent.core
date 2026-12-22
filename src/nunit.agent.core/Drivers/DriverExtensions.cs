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

        // Package settings the engine adds for agents, so that they find and enable
        // extensions as the console asked. The engine has its own copy of these names.
        internal const string EXTENSION_DIRECTORIES_SETTING = "ExtensionDirectories";
        internal const string ENABLED_EXTENSIONS_SETTING = "EnabledExtensions";
        internal const string DISABLED_EXTENSIONS_SETTING = "DisabledExtensions";

        private static readonly char[] DIRECTORY_SEPARATOR = [Path.PathSeparator];
        private static readonly char[] NAME_SEPARATOR = [';'];

        private static readonly Logger log = InternalTrace.GetLogger(typeof(DriverExtensions));

        private static readonly Assembly THIS_ASSEMBLY = typeof(DriverExtensions).Assembly;

        private static readonly object _lock = new object();
        private static IDriverFactory[]? _factories;

        /// <summary>
        /// Gets the driver factories provided by extensions. They are found and
        /// created the first time they are needed, once per process, using the
        /// settings of that first package. The engine gives every package in a
        /// run the same extension settings.
        /// </summary>
        /// <param name="settings">The settings of the package being loaded</param>
        public static IEnumerable<IDriverFactory> GetFactories(PackageSettings settings)
        {
            lock (_lock)
                return _factories ??= FindSafely(() => FindDriverFactories(THIS_ASSEMBLY, settings));
        }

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
            var extensionManager = new ExtensionManager
            {
                PackagePrefixes = [GetPackagePrefix(AssemblyHelper.GetDirectoryName(startAssembly))]
            };

            try
            {
                extensionManager.FindExtensionPoints(THIS_ASSEMBLY);
                extensionManager.FindExtensionAssemblies(startAssembly);
                foreach (var directory in GetValues(settings, EXTENSION_DIRECTORIES_SETTING, DIRECTORY_SEPARATOR))
                {
                    log.Info($"Searching extension directory {directory}");
                    extensionManager.FindExtensionAssemblies(directory);
                }

                extensionManager.InstallExtensions();

                foreach (var typeName in GetValues(settings, ENABLED_EXTENSIONS_SETTING, NAME_SEPARATOR))
                    extensionManager.EnableExtension(typeName, true);
                foreach (var typeName in GetValues(settings, DISABLED_EXTENSIONS_SETTING, NAME_SEPARATOR))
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

        private static string[] GetValues(PackageSettings settings, string name, char[] separator) =>
            settings.HasSetting(name) && settings.GetSetting(name) is string value
                ? value.Split(separator, StringSplitOptions.RemoveEmptyEntries)
                : [];

        /// <summary>
        /// Run a search for driver factories, finding none if it fails. A broken
        /// extension package then costs only the frameworks extensions support,
        /// and the agent can still run NUnit 3 and 4 tests. Without this, the
        /// failure would be cached and thrown for every driver requested.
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
