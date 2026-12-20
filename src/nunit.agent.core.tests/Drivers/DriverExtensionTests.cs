// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NSubstitute;
using NUnit.Engine.Drivers;
using NUnit.Engine.Extensibility;
using NUnit.Extensibility;
using NUnit.Framework;

namespace NUnit.Engine.Services
{
    /// <summary>
    /// Tests of framework driver extensions hosted by the agent.
    /// </summary>
    public class DriverExtensionTests
    {
        private const string DRIVER_EXTENSION_POINT = "/NUnit/Agent/FrameworkDrivers";

        private static readonly Assembly AGENT_CORE = typeof(DriverService).Assembly;
        private static readonly string MOCK_ASSEMBLY =
            Path.Combine(TestContext.CurrentContext.TestDirectory, "mock-assembly.dll");

        [Test]
        public void AgentDeclaresDriverFactoryExtensionPoint()
        {
            var manager = new ExtensionManager();
            manager.FindExtensionPoints(AGENT_CORE);

            var ep = manager.GetExtensionPoint(typeof(IDriverFactory));

            Assert.That(ep, Is.Not.Null, "No IDriverFactory extension point");
            Assert.That(ep!.Path, Is.EqualTo(DRIVER_EXTENSION_POINT));
        }

        [Test]
        public void AgentHasNoSpecialV2DriverExtensionPoint()
        {
            var manager = new ExtensionManager();
            manager.FindExtensionPoints(AGENT_CORE);

            Assert.That(manager.GetExtensionPoint(typeof(IFrameworkDriver)), Is.Null);
        }

        [Test]
        public void FactoryExtensionIsInstalledAtAgentExtensionPoint()
        {
            var manager = new ExtensionManager();
            manager.FindExtensionPoints(AGENT_CORE);

            // This test assembly holds FakeDriverFactory, below
            var thisAssembly = typeof(DriverExtensionTests).Assembly.Location;
            manager.FindExtensionsInAssembly(new ExtensionAssembly(thisAssembly, false));

            var node = manager.GetExtensionNodes(DRIVER_EXTENSION_POINT)
                .SingleOrDefault(n => n.TypeName == typeof(FakeDriverFactory).FullName);
            Assert.That(node, Is.Not.Null, "FakeDriverFactory was not installed at the driver extension point");
        }

        [Test]
        public void ExtensionFactoryIsTriedBeforeBuiltInFactory()
        {
            var extensionDriver = Substitute.For<IFrameworkDriver>();
            var factory = Substitute.For<IDriverFactory>();
            factory.IsSupportedTestFramework(Arg.Is<AssemblyName>(n => n.Name == "nunit.framework")).Returns(true);
#if NETFRAMEWORK
            factory.GetDriver(Arg.Any<AppDomain>(), Arg.Any<string>(), Arg.Any<AssemblyName>()).Returns(extensionDriver);
#else
            factory.GetDriver(Arg.Any<string>(), Arg.Any<AssemblyName>()).Returns(extensionDriver);
#endif
            var service = new DriverService(new[] { factory });

            var driver = service.GetDriver(AppDomain.CurrentDomain, new TestPackage(MOCK_ASSEMBLY), MOCK_ASSEMBLY, null, false);

            Assert.That(driver, Is.SameAs(extensionDriver));
        }

        [Test]
        public void BuiltInFactoryIsUsedWhenNoExtensionMatches()
        {
            var factory = Substitute.For<IDriverFactory>();
            factory.IsSupportedTestFramework(Arg.Any<AssemblyName>()).Returns(false);
            var service = new DriverService(new[] { factory });

            var driver = service.GetDriver(AppDomain.CurrentDomain, new TestPackage(MOCK_ASSEMBLY), MOCK_ASSEMBLY, null, false);

            Assert.That(driver, Is.InstanceOf<NUnitFrameworkDriver>());
        }
    }

    /// <summary>
    /// A driver factory extension that supports no framework, used to check
    /// that an IDriverFactory extension is installed at the agent's extension point.
    /// </summary>
    [Extension]
    public class FakeDriverFactory : IDriverFactory
    {
        public bool IsSupportedTestFramework(AssemblyName reference) => false;

        public IFrameworkDriver GetDriver(AppDomain domain, string id, AssemblyName reference) =>
            throw new NotSupportedException();

        public IFrameworkDriver GetDriver(string id, AssemblyName reference) =>
            throw new NotSupportedException();
    }
}
