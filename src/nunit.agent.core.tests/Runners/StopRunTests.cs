// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using NSubstitute;
using NUnit.Common;
using NUnit.Engine.Drivers;
using NUnit.Engine.Extensibility;
using NUnit.Framework;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// Tests of stopping a run at each stage, using a driver that we control.
    /// </summary>
    public class StopRunTests
    {
        private const int WAIT_TIMEOUT = 5000;
        private const string LOAD_RESULT = "<test-suite type='Assembly' id='1-1' name='test.dll' fullname='/test.dll' runstate='Runnable' testcasecount='3'/>";
        private const string RUN_RESULT = "<test-suite type='Assembly' id='1-1' name='test.dll' fullname='/test.dll' result='Passed'/>";

        private IDriverService _driverService;
        private IFrameworkDriver _driver;
        private FakeTestAgentRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _driver = Substitute.For<IFrameworkDriver>();
            _driver.Load(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>()).Returns(LOAD_RESULT);
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns(RUN_RESULT);

            _driverService = Substitute.For<IDriverService>();
            _driverService.GetDriver(Arg.Any<AppDomain>(), Arg.Any<TestPackage>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(_driver);

            _runner = new FakeTestAgentRunner(new TestPackage("test.dll").SubPackages[0], _driverService);
        }

        [TearDown]
        public void TearDown() => _runner.Dispose();

        [Test]
        public void NoTestsAreRunAfterStopWhileLoading([Values] bool force)
        {
            using var loading = new ManualResetEventSlim();
            using var finishLoading = new ManualResetEventSlim();
            _driver.Load(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>()).Returns(_ =>
            {
                loading.Set();
                finishLoading.Wait(WAIT_TIMEOUT);
                return LOAD_RESULT;
            });

            var run = Task.Run(() => _runner.Run(null, TestFilter.Empty));
            Assert.That(loading.Wait(WAIT_TIMEOUT), "The tests were not loaded");
            var stop = Task.Run(() => Stop(force));
            bool stopReturned = stop.Wait(1000);
            finishLoading.Set();
            Assert.That(run.Wait(WAIT_TIMEOUT), "The run did not end");
            stop.Wait(WAIT_TIMEOUT);

            Assert.Multiple(() =>
            {
                Assert.That(stopReturned, "The stop waited for loading to finish");
                _driver.Received(1).Load(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>());
                _driver.DidNotReceive().Run(Arg.Any<ITestEventListener>(), Arg.Any<string>());
                CheckCancelled(run.Result.Xml);
            });
        }

        [Test]
        public void StopBeforeFirstEventIsSentAfterIt([Values] bool force)
        {
            // Frameworks ignore a stop that arrives before they have started the run
            bool started = false;
            bool? startedWhenStopped = null;
            using var stopped = new ManualResetEventSlim();
            _driver.When(d => d.RequestStop()).Do(_ => OnStop());
            _driver.When(d => d.ForcedStop()).Do(_ => OnStop());
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns(call =>
            {
                Stop(force);
                started = true;
                call.Arg<ITestEventListener>().OnTestEvent("<start-suite/>");
                stopped.Wait(1000);
                return RUN_RESULT;
            });
            var listener = Substitute.For<ITestEventListener>();

            _runner.Run(listener, TestFilter.Empty);

            Assert.That(startedWhenStopped, Is.True);
            _driver.Received(force ? 0 : 1).RequestStop();
            _driver.Received(force ? 1 : 0).ForcedStop();
            listener.Received(1).OnTestEvent("<start-suite/>");

            void OnStop()
            {
                startedWhenStopped = started;
                stopped.Set();
            }
        }

        [Test]
        public void PendingForcedStopFallsBackToRequestIfNotSupported()
        {
            using var stopped = new ManualResetEventSlim();
            _driver.When(d => d.ForcedStop()).Do(_ => throw new NotSupportedException());
            _driver.When(d => d.RequestStop()).Do(_ => stopped.Set());
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns(call =>
            {
                _runner.ForcedStop();
                call.Arg<ITestEventListener>().OnTestEvent("<start-suite/>");
                Assert.That(stopped.Wait(WAIT_TIMEOUT), "The framework was not asked to stop");
                return RUN_RESULT;
            });

            _runner.Run(null, TestFilter.Empty);
        }

        [Test]
        public void StopIsIgnoredWhenNoTestsAreRunning([Values] bool force, [Values] bool loaded)
        {
            if (loaded)
                _runner.Load();

            Stop(force);

            _driver.Received(loaded ? 1 : 0).Load(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>());
            _driver.DidNotReceive().RequestStop();
            _driver.DidNotReceive().ForcedStop();
            Assert.That(_runner.Run(null, TestFilter.Empty).Xml.GetAttribute("result"), Is.EqualTo("Passed"));
        }

        [Test]
        public void NextRunIsNotStopped()
        {
            int loads = 0;
            _driver.Load(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>()).Returns(_ =>
            {
                if (++loads == 1)
                    _runner.RequestStop();
                return LOAD_RESULT;
            });

            CheckCancelled(_runner.Run(null, TestFilter.Empty).Xml);
            Assert.That(_runner.Run(null, TestFilter.Empty).Xml.GetAttribute("result"), Is.EqualTo("Passed"));
        }

        [Test, Repeat(50)]
        public void NextRunIsNotStoppedByDelayedStop([Values] bool force)
        {
            // The first run ends as soon as its pending stop has been queued
            int runs = 0;
            int stopsOfSecondRun = 0;
            _driver.When(d => d.RequestStop()).Do(_ => OnStop());
            _driver.When(d => d.ForcedStop()).Do(_ => OnStop());
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns(call =>
            {
                bool isFirst = Interlocked.Increment(ref runs) == 1;
                if (isFirst)
                    Stop(force);
                call.Arg<ITestEventListener>().OnTestEvent("<start-suite/>");
                if (!isFirst)
                    Thread.Sleep(10);
                return RUN_RESULT;
            });

            _runner.Run(null, TestFilter.Empty);
            _runner.Run(null, TestFilter.Empty);

            Assert.That(runs, Is.EqualTo(2));
            Assert.That(Volatile.Read(ref stopsOfSecondRun), Is.Zero);

            void OnStop()
            {
                if (Volatile.Read(ref runs) == 2)
                    Interlocked.Increment(ref stopsOfSecondRun);
            }
        }

        [Test]
        public void NextRunWaitsForStopOfPreviousRun([Values] bool force, [Values] bool stopBeforeFirstEvent)
        {
            int runs = 0;
            using var stopping = new ManualResetEventSlim();
            using var finishStopping = new ManualResetEventSlim();
            using var secondRunStarted = new ManualResetEventSlim();
            _driver.When(d => d.RequestStop()).Do(_ => OnStop());
            _driver.When(d => d.ForcedStop()).Do(_ => OnStop());
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns(call =>
            {
                if (Interlocked.Increment(ref runs) == 2)
                {
                    secondRunStarted.Set();
                    return RUN_RESULT;
                }

                if (stopBeforeFirstEvent)
                    Stop(force);
                call.Arg<ITestEventListener>().OnTestEvent("<start-suite/>");
                if (!stopBeforeFirstEvent)
                    Task.Run(() => Stop(force));
                stopping.Wait(WAIT_TIMEOUT);
                return RUN_RESULT;
            });

            try
            {
                var firstRun = Task.Run(() => _runner.Run(null, TestFilter.Empty));
                Assert.That(firstRun.Wait(WAIT_TIMEOUT), "The run didn't end while the stop was in progress");
                Assert.That(stopping.IsSet, "The driver was not stopped");

                var secondRun = Task.Run(() => _runner.Run(null, TestFilter.Empty));
                bool startedTooSoon = secondRunStarted.Wait(200);
                finishStopping.Set();

                Assert.That(secondRun.Wait(WAIT_TIMEOUT), "The second run did not end");
                Assert.That(startedTooSoon, Is.False, "The second run started while the first was being stopped");
                Assert.That(secondRun.Result.Xml.GetAttribute("result"), Is.EqualTo("Passed"));
            }
            finally
            {
                finishStopping.Set();
            }

            void OnStop()
            {
                stopping.Set();
                finishStopping.Wait(WAIT_TIMEOUT);
            }
        }

        [Test]
        public void NextRunFailsIfStopOfPreviousRunDoesNotFinish([Values] bool force)
        {
            int runs = 0;
            using var stopping = new ManualResetEventSlim();
            using var finishStopping = new ManualResetEventSlim();
            using var stopFinished = new ManualResetEventSlim();
            _runner.EarlierStopTimeout = 100;
            _driver.When(d => d.RequestStop()).Do(_ => OnStop());
            _driver.When(d => d.ForcedStop()).Do(_ => OnStop());
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns(call =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                {
                    call.Arg<ITestEventListener>().OnTestEvent("<start-suite/>");
                    Task.Run(() =>
                    {
                        Stop(force);
                        stopFinished.Set();
                    });
                    stopping.Wait(WAIT_TIMEOUT);
                }
                return RUN_RESULT;
            });

            try
            {
                _runner.Run(null, TestFilter.Empty);
                Assert.That(stopping.IsSet, "The driver was not stopped");

                Assert.That(() => _runner.Run(null, TestFilter.Empty),
                    Throws.TypeOf<NUnitEngineException>().With.Message.Contains("earlier run is still being stopped"));
                Assert.That(runs, Is.EqualTo(1), "The driver was used for a second run");

                // Once the stop has finished, tests can be run again
                finishStopping.Set();
                Assert.That(stopFinished.Wait(WAIT_TIMEOUT), "The stop did not finish");
                Assert.That(_runner.Run(null, TestFilter.Empty).Xml.GetAttribute("result"), Is.EqualTo("Passed"));
            }
            finally
            {
                finishStopping.Set();
                stopFinished.Wait(WAIT_TIMEOUT);
            }

            void OnStop()
            {
                stopping.Set();
                finishStopping.Wait(WAIT_TIMEOUT);
            }
        }

        [Test]
        public void LoadingProblemIsReportedInSpiteOfStop()
        {
            int loads = 0;
            _driver.Load(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>()).Returns(_ =>
            {
                if (++loads == 1)
                    _runner.RequestStop();
                return LOAD_RESULT.Replace("'Runnable'", "'NotRunnable'");
            });
            _driver.Run(Arg.Any<ITestEventListener>(), Arg.Any<string>()).Returns("<test-suite result='Failed' label='Invalid'/>");

            Assert.That(_runner.Run(null, TestFilter.Empty).Xml.GetAttribute("label"), Is.EqualTo("Invalid"));
        }

        private void Stop(bool force)
        {
            if (force)
                _runner.ForcedStop();
            else
                _runner.RequestStop();
        }

        private static void CheckCancelled(XmlNode result)
        {
            Assert.Multiple(() =>
            {
                Assert.That(result.Name, Is.EqualTo("test-suite"));
                Assert.That(result.GetAttribute("type"), Is.EqualTo("Assembly"));
                Assert.That(result.GetAttribute("id"), Is.EqualTo("1-1"));
                Assert.That(result.GetAttribute("fullname"), Is.EqualTo("/test.dll"));
                Assert.That(result.GetAttribute("result"), Is.EqualTo("Failed"));
                Assert.That(result.GetAttribute("label"), Is.EqualTo("Cancelled"));
                Assert.That(result.GetAttribute("total"), Is.EqualTo("0"));
                Assert.That(result.SelectSingleNode("failure/message")?.InnerText, Does.Contain("stopped"));
            });
        }
    }
}
