// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.IO;
using System.Linq;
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
            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly);

            Assert.That(factories, Has.Some.InstanceOf<FakeDriverFactory>());
        }

        [Test]
        public void ExtensionsForOtherHostsAreSkipped()
        {
            var factories = DriverExtensions.FindDriverFactories(typeof(DriverDiscoveryTests).Assembly);

            Assert.That(factories.Select(f => f.GetType()), Is.EqualTo(new[] { typeof(FakeDriverFactory) }));
        }

        [Test]
        public void FactoriesAreFoundOncePerProcess()
        {
            var first = DriverExtensions.Factories;
            var second = DriverExtensions.Factories;

            Assert.That(second, Is.SameAs(first));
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
