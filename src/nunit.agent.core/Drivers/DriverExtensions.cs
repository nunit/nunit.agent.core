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

        private static readonly Lazy<IDriverFactory[]> _factories =
            new Lazy<IDriverFactory[]>(() => FindDriverFactories(THIS_ASSEMBLY));

        /// <summary>
        /// Gets the driver factories provided by extensions. They are found
        /// and created the first time they are needed, once per process.
        /// </summary>
        public static IEnumerable<IDriverFactory> Factories => _factories.Value;

        /// <summary>
        /// Find the driver factories provided by extensions, searching from
        /// the directory of the starting assembly up to the root.
        /// </summary>
        /// <param name="startAssembly">The assembly whose directory starts the search</param>
        internal static IDriverFactory[] FindDriverFactories(Assembly startAssembly)
        {
            var extensionManager = new ExtensionManager
            {
                PackagePrefixes = [GetPackagePrefix(AssemblyHelper.GetDirectoryName(startAssembly))]
            };

            try
            {
                extensionManager.FindExtensionPoints(THIS_ASSEMBLY);
                extensionManager.FindExtensionAssemblies(startAssembly);
                extensionManager.InstallExtensions();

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
