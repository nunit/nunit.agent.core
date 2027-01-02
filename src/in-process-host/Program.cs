// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using NUnit.Common;
using NUnit.Engine;
using NUnit.Engine.Agents;

namespace NUnit.TestData
{
    /// <summary>
    /// A program that runs tests in its own process, as a GUI might. It's used to
    /// test that a test assembly is released, which our own tests can't do directly:
    /// they use nunit.framework themselves, and a framework shared with the host
    /// keeps references to the test assembly.
    /// </summary>
    /// <remarks>
    /// The arguments are the path to a test assembly and any number of commands.
    /// Each command writes one line, ending with the state of the assembly file.
    /// </remarks>
    public static class Program
    {
        private static string _testAssembly = string.Empty;
        private static Assembly? _heldAssembly;

        public static int Main(string[] args)
        {
            _testAssembly = Path.GetFullPath(args[0]);
            InternalTrace.Initialize(_testAssembly + ".log", InternalTraceLevel.Warning);

            foreach (string command in args.Skip(1))
            {
                string output = Execute(command);
                Console.WriteLine($"{command}: {output} {GetFileState()}");
            }

            GC.KeepAlive(_heldAssembly);
            return 0;
        }

        // Not inlined, so that nothing here is still referenced when we check the file
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Execute(string command)
        {
            const string REPLACE = "replace=";
            if (command.StartsWith(REPLACE))
            {
                File.Copy(command.Substring(REPLACE.Length), _testAssembly, true);
                return "done";
            }

            using var runner = new InProcessTestAgent(Guid.NewGuid()).CreateRunner(new TestPackage(_testAssembly).SubPackages[0]);
            switch (command)
            {
                case "explore":
                    return GetTests(runner.Explore(TestFilter.Empty));

                case "run":
                    return GetTests(runner.Run(null!, TestFilter.Empty));

                // The file must be released by Unload, without waiting for Dispose
                case "unload":
                    runner.Explore(TestFilter.Empty);
                    runner.Unload();
                    string state = GetFileState();
                    return $"{state} {GetTests(runner.Explore(TestFilter.Empty))}";

                case "reload":
                    runner.Load();
                    return GetTests(runner.Reload());

                // Simulates tests that leave something behind, such as a thread
                case "hold":
                    runner.Load();
                    _heldAssembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => !a.IsDynamic && a.Location == _testAssembly);
                    return "done";

                default:
                    throw new ArgumentException($"Unknown command: {command}");
            }
        }

        private static string GetTests(TestEngineResult result)
        {
            // The part of the id before the hyphen identifies the package, which is new for each runner
            var tests = result.Xml.SelectNodes("//test-case")!.Cast<XmlNode>()
                .Select(test => $"{test.GetAttribute("name")}={test.GetAttribute("id")!.Split('-')[1]}:{test.GetAttribute("result")}");
            return string.Join(",", tests.DefaultIfEmpty(result.Xml.GetAttribute("testcasecount")!));
        }

        private static string GetFileState()
        {
            try
            {
                // Fails while the assembly is loaded
                using (new FileStream(_testAssembly, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    return "free";
            }
            catch (IOException)
            {
                return "locked";
            }
        }
    }
}
