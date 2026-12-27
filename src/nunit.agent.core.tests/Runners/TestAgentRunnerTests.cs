// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using NUnit.Common;
using NUnit.Framework;
using NUnit.Framework.Internal;
using NUnit.Engine.Runners;
using NUnit.TestData.Assemblies;
#if NETCOREAPP
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using NUnit.Engine.Drivers;
using NUnit.Engine.Internal;
#endif

namespace NUnit.Engine.Runners
{
    [TestFixture(typeof(LocalTestRunner))]
#if NETFRAMEWORK
    [TestFixture(typeof(TestDomainRunner))]
#endif
    internal class TestAgentRunnerTests<TRunner> : ITestEventListener
        where TRunner : TestAgentRunner
    {
        protected TestPackage _package;
        protected TRunner _runner;

        [SetUp]
        public void Initialize()
        {
            var mockAssemblyPath = Path.Combine(TestContext.CurrentContext.TestDirectory, "mock-assembly.dll");

            _package = new TestPackage(mockAssemblyPath).SubPackages[0];

            _runner = (TRunner)Activator.CreateInstance(typeof(TRunner), _package)!;
        }

        [TearDown]
        public void Cleanup()
        {
            if (_runner is not null)
                _runner.Dispose();
        }

        [Test]
        public void Load()
        {
            var result = _runner.Load();
            CheckLoadResult(result);
        }

        [Test]
        public void LoadAfterUnload()
        {
            _runner.Load();
            _runner.Unload();

            CheckLoadResult(_runner.Load());
        }

        [Test]
        public void RunAfterUnload()
        {
            _runner.Load();
            _runner.Unload();

            CheckRunResult(_runner.Run(null, TestFilter.Empty));
        }

#if NETCOREAPP
        [Test]
        public void UnloadDetachesAssemblyResolver()
        {
            _runner.Load();
            var (context, strategies) = GetResolver();

            int callsBeforeProbe = strategies.Sum(strategy => strategy.Calls);
            ResolveMissingAssembly(context);
            int callsBeforeUnload = strategies.Sum(strategy => strategy.Calls);
            Assert.That(callsBeforeUnload, Is.GreaterThan(callsBeforeProbe), "The loaded resolver was not called.");

            _runner.Unload();
            Assert.That(_runner.IsPackageLoaded, Is.False);
            ResolveMissingAssembly(context);
            Assert.That(strategies.Sum(strategy => strategy.Calls), Is.EqualTo(callsBeforeUnload),
                "The unloaded driver's resolver is still subscribed.");
        }

        [Test]
        public void ReloadDetachesPreviousAssemblyResolver()
        {
            _runner.Load();
            var (previousContext, previousStrategies) = GetResolver();

            int callsBeforeProbe = previousStrategies.Sum(strategy => strategy.Calls);
            ResolveMissingAssembly(previousContext);
            int callsBeforeReload = previousStrategies.Sum(strategy => strategy.Calls);
            Assert.That(callsBeforeReload, Is.GreaterThan(callsBeforeProbe), "The loaded resolver was not called.");

            CheckLoadResult(_runner.Reload());
            var (currentContext, currentStrategies) = GetResolver();
            int currentCalls = currentStrategies.Sum(strategy => strategy.Calls);
            ResolveMissingAssembly(previousContext);
            if (!ReferenceEquals(previousContext, currentContext))
                ResolveMissingAssembly(currentContext);

            Assert.Multiple(() =>
            {
                Assert.That(previousStrategies.Sum(strategy => strategy.Calls), Is.EqualTo(callsBeforeReload),
                    "The previous driver's resolver is still subscribed.");
                Assert.That(currentStrategies.Sum(strategy => strategy.Calls), Is.GreaterThan(currentCalls),
                    "The replacement resolver was not called.");
            });
        }

        private (AssemblyLoadContext Context, List<ResolutionStrategy> Strategies) GetResolver()
        {
            var field = typeof(TestAgentRunner).GetField("_driver", BindingFlags.Instance | BindingFlags.NonPublic).ShouldNotBeNull();
            var driver = (NUnitFrameworkDriver)field.GetValue(_runner).ShouldNotBeNull();
            // Use the context actually selected by the driver, which may differ from the fixture's context.
            var assembly = AssemblyHelper.FindLoadedAssemblyByPath(Path.GetFullPath(_package.FullName!)).ShouldNotBeNull();
            var context = AssemblyLoadContext.GetLoadContext(assembly).ShouldNotBeNull();
            return (context, driver.ResolutionStrategies.ShouldNotBeNull());
        }

        private static void ResolveMissingAssembly(AssemblyLoadContext context)
        {
            var missingAssembly = new AssemblyName($"NUnit.Missing.{Guid.NewGuid():N}");
            Assert.That(() => context.LoadFromAssemblyName(missingAssembly), Throws.TypeOf<FileNotFoundException>());
        }
#endif

#if NETCOREAPP3_1_OR_GREATER
        [Test]
        public void ListResolutionStats()
        {
            _package.AddSetting(SettingDefinitions.ListResolutionStats.WithValue(true), true);
            var result = _runner.Load();
            CheckLoadResult(result);
        }
#endif

        [Test]
        public void CountTestCases()
        {
            int count = _runner.CountTestCases(TestFilter.Empty);
            Assert.That(_runner.IsPackageLoaded, "Package was not loaded automatically");
            Assert.That(count, Is.EqualTo(MockAssembly.Tests));
        }

        [Test]
        public void Explore()
        {
            var result = _runner.Explore(TestFilter.Empty);
            CheckLoadResult(result);
        }

        [Test]
        public void Run()
        {
            var result = _runner.Run(null, TestFilter.Empty);
            CheckRunResult(result);
        }

        //[Test]
        public void RunAsync()
        {
            var asyncResult = _runner.RunAsync(null, TestFilter.Empty);
            asyncResult.Wait(-1);
            Assert.That(asyncResult.IsComplete, "Async result is not complete");

            CheckRunResult(asyncResult.EngineResult);
        }

        private void CheckLoadResult(TestEngineResult result)
        {
            Assert.That(_runner.IsPackageLoaded, "Package was not loaded automatically");
            Assert.That(result.IsSingle);
            var node = result.XmlNodes[0];
            Assert.That(node.Name, Is.EqualTo("test-suite"));
            Assert.That(node.GetAttribute("type"), Is.EqualTo("Assembly"));
            Assert.That(node.GetAttribute("testcasecount", 0), Is.EqualTo(MockAssembly.Tests));
            Assert.That(node.GetAttribute("runstate"), Is.EqualTo("Runnable"));
        }

        private void CheckRunResult(TestEngineResult result)
        {
            CheckLoadResult(result);
            var node = result.XmlNodes[0];
            Assert.That(node.GetAttribute("passed", 0), Is.EqualTo(MockAssembly.Passed_Raw));
            Assert.That(node.GetAttribute("failed", 0), Is.EqualTo(MockAssembly.Failed_Raw));
            Assert.That(node.GetAttribute("skipped", 0), Is.EqualTo(MockAssembly.Skipped));
            Assert.That(node.GetAttribute("inconclusive", 0), Is.EqualTo(MockAssembly.Inconclusive));
        }

        public void OnTestEvent(string report)
        {
            // Do nothing
        }
    }
}
