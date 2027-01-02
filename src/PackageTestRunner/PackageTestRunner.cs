// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.IO;
using System.Linq;
using NUnit.Common;
using NUnit.Engine;
using NUnit.Engine.Agents;
using NUnit.TextDisplay;

namespace NUnit.Agents
{
    /// <summary>
    /// Runs the tests in the same way as an agent process, or with the --inprocess
    /// option, in the same way as a runner that uses the in-process agent.
    /// </summary>
    public class PackageTestRunner : NUnitAgent<PackageTestRunner>
    {
        private const string IN_PROCESS_OPTION = "--inprocess";

        public static void Main(string[] args)
        {
            // The option is ours. Agents don't recognize it.
            if (args.Contains(IN_PROCESS_OPTION))
                ExecuteInProcess(new AgentOptions(args.Where(arg => arg != IN_PROCESS_OPTION).ToArray()));
            else
                Execute(args);
        }

        private static void ExecuteInProcess(AgentOptions options)
        {
            InternalTrace.Initialize(Path.Combine(options.WorkDirectory, "in-process-agent.log"), options.TraceLevel);

            try
            {
                var writer = new ColorConsoleWriter();
                ResultReporter.WriteHeader(writer);
                writer.WriteLine("Using the in-process agent");

                using var agent = new InProcessTestAgent(Guid.NewGuid());
                agent.Start();

                TestEngineResult result;
                using (var runner = agent.CreateRunner(new TestPackage(options.Files[0]).SubPackages[0]))
                    result = runner.Run(null!, TestFilter.Empty);

                agent.Stop();

                new ResultReporter().ReportResults(new ResultSummary(result.Xml), writer);

                var pathToResultFile = Path.Combine(options.WorkDirectory, "TestResult.xml");
                AgentDirectRunner.WriteResultFile(result.Xml, pathToResultFile);
                writer.WriteLine($"Saved result file as {pathToResultFile}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.Exit(AgentExitCodes.UNEXPECTED_EXCEPTION);
            }

            // Don't wait for any threads the tests leave running
            Environment.Exit(AgentExitCodes.OK);
        }
    }
}
