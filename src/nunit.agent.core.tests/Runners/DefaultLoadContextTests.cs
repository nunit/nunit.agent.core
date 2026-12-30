// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETCOREAPP
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyModel;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    [NonParallelizable]
    public class DefaultLoadContextTests
    {
        private static readonly SettingDefinition<bool> UseDefaultContext = new(SettingDefinitions.UseDefaultAssemblyLoadContext, false);
        [Test]
        public void RunUsesDefaultContextEvenWhenTheAssemblyIsAlreadyLoadedElsewhere()
        {
            var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "load-context-probe.dll");
            var previousContext = new AssemblyLoadContext("TestAssemblyPreviouslyLoaded", isCollectible: true);
            try
            {
                Assembly previouslyLoaded = previousContext.LoadFromAssemblyPath(path);
                Assert.That(AssemblyLoadContext.GetLoadContext(previouslyLoaded), Is.SameAs(previousContext));

                var package = new TestPackage(path).SubPackages[0];
                package.AddSetting(UseDefaultContext.WithValue(true), false);
                using var runner = new LocalTestRunner(package);
                var result = runner.Run(null, TestFilter.Empty);

                Assert.That(result.Xml.GetAttribute("passed", 0), Is.EqualTo(2), result.Xml.OuterXml);
                AssertDuplicatePathIsRejected(path);
            }
            finally
            {
                previousContext.Unload();
            }
        }

        [TestCase(null)]
        [TestCase(false)]
        public void RunWithoutDefaultContextReusesTheHostLoadedAssembly(bool? useDefault)
        {
            // Use an independent assembly identity so the collectible context in the
            // explicit-default test cannot affect this host-loaded control.
            string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "host-loaded-probe.dll");
            Assembly hostAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            Assert.That(AssemblyLoadContext.GetLoadContext(hostAssembly), Is.SameAs(AssemblyLoadContext.Default));

            var package = new TestPackage(path).SubPackages[0];
            if (useDefault.HasValue)
                package.AddSetting(UseDefaultContext.WithValue(useDefault.Value), false);

            using var runner = new LocalTestRunner(package);
            var result = runner.Run(null, TestFilter.Empty);

            Assert.That(result.Xml.GetAttribute("passed", 0), Is.EqualTo(2), result.Xml.OuterXml);
        }

        [TestCase(null)]
        [TestCase(false)]
        public void RunWithoutDefaultContextUsesTheNewerDependency(bool? useDefault)
        {
            // The agent/test host already has DependencyModel 8 loaded. The probe has
            // its own DependencyModel 10 payload in a separate fixture directory.
            Assert.That(typeof(DependencyContext).Assembly.GetName().Version!.Major, Is.LessThan(10));
            string path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
                "..", "load-context-isolation", "net8.0", "load-context-isolation-probe.dll"));

            // The host has not loaded this test assembly, so it can load in a separate context.
            var package = new TestPackage(path).SubPackages[0];
            if (useDefault.HasValue)
                package.AddSetting(UseDefaultContext.WithValue(useDefault.Value), false);

            using var runner = new LocalTestRunner(package);
            var isolatedResult = runner.Run(null, new TestFilter("<filter><test>NUnit.TestData.LoadContext.IsolatedDependencyTests</test></filter>"));
            Assert.That(isolatedResult.Xml.GetAttribute("passed", 0), Is.EqualTo(1), isolatedResult.Xml.OuterXml);
        }

        private static void AssertDuplicatePathIsRejected(string originalPath)
        {
            // Loading an identical assembly from another location can silently return
            // the first assembly in the default context. A new package must not run it.
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string duplicatePath = Path.Combine(directory, Path.GetFileName(originalPath));
            try
            {
                File.Copy(originalPath, duplicatePath);
                var package = new TestPackage(duplicatePath).SubPackages[0];
                package.AddSetting(UseDefaultContext.WithValue(true), false);
                using var runner = new LocalTestRunner(package);

                var error = Assert.Throws<NUnitEngineException>(() => runner.Load());
                Assert.That(error!.Message, Does.Contain(duplicatePath));
                Assert.That(error.InnerException, Is.TypeOf<FileLoadException>());
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
#endif
