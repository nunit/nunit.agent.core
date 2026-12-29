// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETCOREAPP
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    [NonParallelizable]
    public class DefaultLoadContextTests
    {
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
