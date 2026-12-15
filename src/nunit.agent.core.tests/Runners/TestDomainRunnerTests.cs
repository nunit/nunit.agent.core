// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETFRAMEWORK
using System;
using System.IO;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    internal class TestDomainRunnerTests
    {
        [Test]
        public void UnloadClearsLoadedState()
        {
            using var runner = CreateRunner();
            runner.Load();
            runner.Unload();

            Assert.That(runner.IsPackageLoaded, Is.False);
        }

        [Test]
        public void RepeatedReloadUnloadsEachPreviousDomain()
        {
            using var runner = CreateRunner();
            runner.Load();

            for (var reload = 0; reload < 2; reload++)
            {
                var previousDomain = runner.Domain;
                runner.Reload();

                var exception = RecordException(() => previousDomain.GetAssemblies());
                if (exception is null)
                    AppDomain.Unload(previousDomain);

                Assert.That(exception, Is.TypeOf<AppDomainUnloadedException>());
            }
        }

        private static Exception? RecordException(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (AppDomainUnloadedException ex)
            {
                return ex;
            }
        }

        private static InspectableDomainRunner CreateRunner()
        {
            var assemblyPath = Path.Combine(TestContext.CurrentContext.TestDirectory, "mock-assembly.dll");
            return new InspectableDomainRunner(new TestPackage(assemblyPath).SubPackages[0]);
        }

        private sealed class InspectableDomainRunner : TestDomainRunner
        {
            public InspectableDomainRunner(TestPackage package) : base(package)
            {
            }

            public AppDomain Domain => TestDomain!;
        }
    }
}
#endif
