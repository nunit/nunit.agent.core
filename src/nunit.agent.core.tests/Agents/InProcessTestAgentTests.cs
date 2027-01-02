// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETCOREAPP
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading.Tasks;
using NUnit.Common;
using NUnit.Engine.Runners;
using NUnit.Framework;

namespace NUnit.Engine.Agents
{
    /// <summary>
    /// Tests that a program running tests in its own process can go on to rebuild them.
    /// Most of them use the in-process-host program, which explains why it's needed.
    /// </summary>
    [NonParallelizable]
    public class InProcessTestAgentTests
    {
        private const int HOST_TIMEOUT = 30000;
        private const string TEST_NAME = "TestAssemblyCanUseNewerDependency";

        private string _tempDir;
        private string _testAssembly;

        [SetUp]
        public void CopyTestAssembly()
        {
            // Includes the framework and a deps.json file, as a test project's output does
            var source = Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "load-context-isolation", "net8.0");
            _tempDir = Path.Combine(Path.GetTempPath(), $"InProcessTestAgentTests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(_tempDir, Path.GetFileName(file)));

            _testAssembly = Path.Combine(_tempDir, "load-context-isolation-probe.dll");
        }

        [TearDown]
        public void DeleteTestAssembly()
        {
            Directory.Delete(_tempDir, true);
        }

        [Test]
        [Platform("Win", Reason = "Only Windows locks the file of a loaded assembly")]
        public void AssemblyIsReleasedByDispose([Values("explore", "run", "reload")] string command)
        {
            var output = RunHost(command);

            Assert.That(output[0], Does.Contain(TEST_NAME).Or.StartWith("reload: 1"));
            Assert.That(output[0], Does.EndWith(" free"));
        }

        [Test]
        [Platform("Win", Reason = "Only Windows locks the file of a loaded assembly")]
        public void AssemblyIsReleasedByUnload()
        {
            var output = RunHost("unload");

            Assert.That(output[0], Does.StartWith($"unload: free {TEST_NAME}"));
        }

        [Test]
        public void TestsCanBeRebuiltAndLoadedAgain()
        {
            var rebuilt = Path.Combine(TestContext.CurrentContext.TestDirectory, "host-loaded-probe.dll");

            var output = RunHost("explore", "replace=" + rebuilt, "explore");

            Assert.That(output, Has.Length.EqualTo(3));
            Assert.That(output[0], Does.Contain(TEST_NAME));
            Assert.That(output[2], Does.Contain("=1").And.Not.Contain(TEST_NAME));
        }

        [Test]
        public void EachRunnerAssignsTheSameIds()
        {
            var output = RunHost("explore", "run", "run");

            string id = GetId(output[0]);
            Assert.That(output.Select(GetId), Is.All.EqualTo(id), string.Join(Environment.NewLine, output));
            Assert.That(output[1], Does.Contain(":Passed"));

            static string GetId(string line) => line.Substring(line.IndexOf('=') + 1).Split(':')[0];
        }

        [Test]
        public void TestsCanBeLoadedAgainIfTheAssemblyIsNotReleased()
        {
            var output = RunHost("hold", "run");

            Assert.That(output[1], Does.Contain($"{TEST_NAME}=").And.Contain(":Passed"));
            Assert.That(File.ReadAllText(_testAssembly + ".log"), Does.Contain("still in use").And.Contain(_testAssembly));
        }

        [Test]
        public void OtherAgentsDoNotUnloadTheAssembly()
        {
            // Agents with a process of their own release everything by exiting
            var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
                "..", "load-context-isolation", "net8.0", "load-context-isolation-probe.dll"));
            using var runner = new LocalTestRunner(new TestPackage(path).SubPackages[0]);

            runner.Load();

            var assembly = AssemblyHelper.FindLoadedAssemblyByPath(path);
            Assert.That(assembly, Is.Not.Null);
            Assert.That(AssemblyLoadContext.GetLoadContext(assembly!)!.IsCollectible, Is.False);
        }

        [TestCase("load-context-probe.dll", true)]
        [TestCase("host-loaded-probe.dll", false)]
        public void HostsDefaultContextIsStillUsed(string fileName, bool useDefaultContext)
        {
            // These tests pass only if they are in the host's default context
            var path = Path.Combine(TestContext.CurrentContext.TestDirectory, fileName);
            AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            var package = new TestPackage(path).SubPackages[0];
            package.AddSetting(new SettingDefinition<bool>(SettingDefinitions.UseDefaultAssemblyLoadContext, false).WithValue(useDefaultContext), false);

            for (int i = 0; i < 2; i++)
            {
                using var runner = new InProcessTestAgent(Guid.NewGuid()).CreateRunner(package);
                var result = runner.Run(null!, TestFilter.Empty).Xml;
                Assert.That(result.GetAttribute("passed", 0), Is.EqualTo(2), result.OuterXml);
            }
        }

        // Runs the host's commands on our copy of the test assembly, returning a line for each
        private string[] RunHost(params string[] commands)
        {
            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add(Path.Combine(TestContext.CurrentContext.TestDirectory, "in-process-host.dll"));
            startInfo.ArgumentList.Add(_testAssembly);
            foreach (string command in commands)
                startInfo.ArgumentList.Add(command);

            using var process = Process.Start(startInfo)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(HOST_TIMEOUT))
            {
                process.Kill();
                Assert.Fail("The host program didn't finish");
            }

            Assert.That(process.ExitCode, Is.Zero, output.Result + error.Result);
            return output.Result.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
#endif
