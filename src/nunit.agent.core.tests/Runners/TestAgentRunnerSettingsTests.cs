// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using NSubstitute;
using NUnit.Common;
using NUnit.Engine.Drivers;
using NUnit.Engine.Extensibility;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Checks the settings passed to the framework driver by the common agent runner.
    /// The debugger-related settings are inspected without launching a debugger or pausing a test run.
    /// </summary>
    public class TestAgentRunnerSettingsTests
    {
        private static readonly TestCaseData[] FrameworkSettings =
        [
            new TestCaseData(SettingDefinitions.WorkDirectory.WithValue("test work directory")).SetArgDisplayNames("WorkDirectory"),
            new TestCaseData(SettingDefinitions.InternalTraceLevel.WithValue("Debug")).SetArgDisplayNames("InternalTraceLevel"),
            new TestCaseData(SettingDefinitions.DebugTests.WithValue(true)).SetArgDisplayNames("DebugTests=true"),
            new TestCaseData(SettingDefinitions.DebugTests.WithValue(false)).SetArgDisplayNames("DebugTests=false"),
            new TestCaseData(SettingDefinitions.PauseBeforeRun.WithValue(true)).SetArgDisplayNames("PauseBeforeRun=true"),
            new TestCaseData(SettingDefinitions.PauseBeforeRun.WithValue(false)).SetArgDisplayNames("PauseBeforeRun=false"),
            new TestCaseData(new SettingDefinition<bool>(SettingDefinitions.UseDefaultAssemblyLoadContext, false).WithValue(true)).SetArgDisplayNames("UseDefaultAssemblyLoadContext=true"),
            new TestCaseData(new SettingDefinition<bool>(SettingDefinitions.UseDefaultAssemblyLoadContext, false).WithValue(false)).SetArgDisplayNames("UseDefaultAssemblyLoadContext=false")
        ];

        [TestCaseSource(nameof(FrameworkSettings))]
        public void SpecifiedFrameworkSettingReachesTheDriver(PackageSetting setting)
        {
            var package = new TestPackage("mock-assembly.dll").SubPackages[0];
            package.AddSetting(setting, false);

            var settings = LoadAndCaptureSettings(package);

            Assert.That(settings.ContainsKey(setting.Name), Is.True, $"Missing framework setting {setting.Name}");
            Assert.That(settings[setting.Name], Is.EqualTo(setting.Value));
        }

        [Test]
        public void UnspecifiedFrameworkSettingsAndAgentOnlySettingAreNotForwarded()
        {
            var package = new TestPackage("mock-assembly.dll").SubPackages[0];
            package.AddSetting(SettingDefinitions.DebugAgent.WithValue(true), false);

            var settings = LoadAndCaptureSettings(package);

            Assert.Multiple(() =>
            {
                Assert.That(settings.ContainsKey(SettingDefinitions.WorkDirectory.Name), Is.False);
                Assert.That(settings.ContainsKey(SettingDefinitions.InternalTraceLevel.Name), Is.False);
                Assert.That(settings.ContainsKey(SettingDefinitions.DebugTests.Name), Is.False);
                Assert.That(settings.ContainsKey(SettingDefinitions.PauseBeforeRun.Name), Is.False);
                Assert.That(settings.ContainsKey(SettingDefinitions.DebugAgent.Name), Is.False);
                Assert.That(settings.ContainsKey(SettingDefinitions.UseDefaultAssemblyLoadContext), Is.False);
            });
        }

        private static IDictionary<string, object> LoadAndCaptureSettings(TestPackage package)
        {
            var driver = Substitute.For<IFrameworkDriver>();
            var driverService = Substitute.For<IDriverService>();
            driverService.GetDriver(AppDomain.CurrentDomain, package, string.Empty, string.Empty, false)
                .ReturnsForAnyArgs(driver);

            IDictionary<string, object>? captured = null;
            driver.Load(Arg.Any<string>(), Arg.Do<IDictionary<string, object>>(settings => captured = settings))
                .Returns("<test-suite type='Assembly' />");

            using var runner = new FakeTestAgentRunner(package, driverService);
            runner.Load();
            Assert.That(captured, Is.Not.Null);
            return captured!;
        }
    }
}
