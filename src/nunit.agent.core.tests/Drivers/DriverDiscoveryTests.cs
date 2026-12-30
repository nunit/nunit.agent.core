// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using NUnit.Common;
using NUnit.Engine.Drivers;
using NUnit.Extensibility;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Tests of finding driver factory extensions on disk.
    /// </summary>
    public class DriverDiscoveryTests
    {
        private static readonly string TEST_ASSEMBLY_PATH = typeof(DriverDiscoveryTests).Assembly.Location;
        private static readonly string TEST_DIRECTORY = Path.GetDirectoryName(TEST_ASSEMBLY_PATH)!;

        // A fake extension package beside the test output, where the search
        // starting from the test assembly finds it. Its .addins file points
        // back to the test assembly, which holds the fake extensions.
        private static readonly string FAKE_PACKAGE = Path.Combine(TEST_DIRECTORY, "NUnit.Extension.FakeDriver");

        private const string EXTENSION_DIRECTORIES = ExtensionSettings.ExtensionDirectories;
        private const string ENABLED_EXTENSIONS = ExtensionSettings.EnabledExtensions;
        private const string DISABLED_EXTENSIONS = ExtensionSettings.DisabledExtensions;

        [OneTimeSetUp]
        public void CreateFakeExtensionPackage()
        {
            var tools = Path.Combine(FAKE_PACKAGE, "tools");
            Directory.CreateDirectory(tools);
            File.WriteAllText(
                Path.Combine(tools, "fake-driver.addins"),
                Path.Combine("..", "..", Path.GetFileName(TEST_ASSEMBLY_PATH)));
        }

        [OneTimeTearDown]
        public void RemoveFakeExtensionPackage()
        {
            Directory.Delete(FAKE_PACKAGE, true);
        }

        [Test]
        public void DriverFactoryExtensionIsFound()
        {
            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly, new PackageSettings());

            Assert.That(factories, Has.Some.InstanceOf<FakeDriverFactory>());
        }

        [Test]
        public void ExtensionsForOtherHostsAreSkipped()
        {
            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly, new PackageSettings());

            // Driver packages in folders above the test output may also be found,
            // so check only that the fake driver is found once and nothing else
            // from the fake package is taken for a driver factory.
            Assert.That(factories, Has.Exactly(1).InstanceOf<FakeDriverFactory>());
        }

        [Test]
        public void AgentCoreIsTheHostOfDrivers()
        {
            var manager = DriverExtensions.CreateExtensionManager(typeof(DriverDiscoveryTests).Assembly);

            Assert.That(manager.HostAssembly, Is.SameAs(typeof(DriverExtensions).Assembly));
        }

        [Test]
        public void FailedSearchFindsNoFactories()
        {
            // For example, an extension whose ExtensibilityVersion isn't a version
            // makes the extension manager throw while it installs extensions.
            var factories = DriverExtensions.FindSafely(() => throw new FormatException("Version string portion was too short or too long."));

            Assert.That(factories, Is.Empty);
        }

        // In-process agents share the host's process, so one run's settings
        // must not affect the next.
        [Test]
        public void DriverCanBeDisabledAfterAnEarlierPackageUsedIt()
        {
            var before = DriverExtensions.GetFactories(new PackageSettings());
            var after = DriverExtensions.GetFactories(SettingsWith(DISABLED_EXTENSIONS, typeof(FakeDriverFactory).FullName!));

            Assert.That(before, Has.Exactly(1).InstanceOf<FakeDriverFactory>());
            Assert.That(after, Has.None.InstanceOf<FakeDriverFactory>());
        }

        [Test]
        public void DriverCanBeEnabledAfterAnEarlierPackageDidNotUseIt()
        {
            var before = DriverExtensions.GetFactories(new PackageSettings());
            var after = DriverExtensions.GetFactories(SettingsWith(ENABLED_EXTENSIONS, typeof(FakeDisabledDriverFactory).FullName!));

            Assert.That(before, Has.None.InstanceOf<FakeDisabledDriverFactory>());
            Assert.That(after, Has.Exactly(1).InstanceOf<FakeDisabledDriverFactory>());
        }

        [Test]
        public void DriverPackageInAnExtensionDirectoryIsFound()
        {
            // Starting from the runtime's own assembly, the upward search can't
            // reach the fake package beside the test output: only the setting can.
            var settings = SettingsWith(EXTENSION_DIRECTORIES, Path.Combine(FAKE_PACKAGE, "tools"));

            var factories = DriverExtensions.FindDriverFactories(typeof(object).Assembly, settings);

            Assert.That(factories, Has.Exactly(1).InstanceOf<FakeDriverFactory>());
        }

        [Test]
        public void DisabledDriverIsNotFound()
        {
            var settings = SettingsWith(DISABLED_EXTENSIONS, "Some.Other.Extension;" + typeof(FakeDriverFactory).FullName);

            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly, settings);

            Assert.That(factories, Has.None.InstanceOf<FakeDriverFactory>());
        }

        [Test]
        public void DriverDisabledByDefaultIsNotFound()
        {
            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly, new PackageSettings());

            Assert.That(factories, Has.None.InstanceOf<FakeDisabledDriverFactory>());
        }

        [Test]
        public void DriverDisabledByDefaultIsFoundWhenEnabled()
        {
            var settings = SettingsWith(ENABLED_EXTENSIONS, typeof(FakeDisabledDriverFactory).FullName!);

            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly, settings);

            Assert.That(factories, Has.Exactly(1).InstanceOf<FakeDisabledDriverFactory>());
        }

        private static PackageSettings SettingsWith(string name, string value)
        {
            var settings = new PackageSettings();
            settings.Add(name, value);
            return settings;
        }

        [TestCase(false, false, "NUnit.Extension.")]
        [TestCase(true, false, "nunit-extension-")]
        [TestCase(false, true, "nunit-extension-")]
        public void PackagePrefixDependsOnChocolateyInstall(bool verificationInDirectory, bool verificationInParent, string expectedPrefix)
        {
            var parent = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            var directory = Path.Combine(parent, "agent");
            Directory.CreateDirectory(directory);
            try
            {
                if (verificationInDirectory)
                    File.WriteAllText(Path.Combine(directory, "VERIFICATION.txt"), string.Empty);
                if (verificationInParent)
                    File.WriteAllText(Path.Combine(parent, "VERIFICATION.txt"), string.Empty);

                Assert.That(DriverExtensions.GetPackagePrefix(directory), Is.EqualTo(expectedPrefix));
            }
            finally
            {
                Directory.Delete(parent, true);
            }
        }
    }

    /// <summary>
    /// A driver factory that is disabled unless enabled by name.
    /// </summary>
    [Extension(Enabled = false)]
    public class FakeDisabledDriverFactory : FakeDriverFactory
    {
    }

    /// <summary>
    /// An extension for a point the agent does not declare,
    /// which the agent should skip.
    /// </summary>
    [Extension]
    public class FakeOtherHostExtension : ITestEventListener
    {
        public void OnTestEvent(string report)
        {
        }
    }
}
