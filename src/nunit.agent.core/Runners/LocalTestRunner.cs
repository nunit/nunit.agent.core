// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System;

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// LocalTestRunner runs tests in the current application domain.
    /// </summary>
    internal class LocalTestRunner : TestAgentRunner
    {
        public LocalTestRunner(TestPackage package) : base(package)
        {
            TestDomain = AppDomain.CurrentDomain;
        }

#if NETCOREAPP
        /// <param name="package">The package to be run</param>
        /// <param name="unloadTestAssembly">True to release the test assembly when it's unloaded, for a
        /// process that continues after that. Otherwise, it stays loaded until the process exits.</param>
        public LocalTestRunner(TestPackage package, bool unloadTestAssembly) : this(package)
        {
            UnloadTestAssembly = unloadTestAssembly;
        }
#endif
    }
}
