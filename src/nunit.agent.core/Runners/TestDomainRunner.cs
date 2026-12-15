// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETFRAMEWORK

namespace NUnit.Engine.Runners
{
    /// <summary>
    /// TestDomainRunner loads and runs tests in a separate
    /// domain whose lifetime it controls.
    /// </summary>
    internal class TestDomainRunner : TestAgentRunner
    {
        private static readonly Logger log = InternalTrace.GetLogger(typeof(TestDomainRunner));

        private readonly DomainManager _domainManager;

        public TestDomainRunner(TestPackage package) : base(package)
        {
            _domainManager = new DomainManager();
        }

        /// <summary>
        /// Load the test package into a new application domain, releasing any
        /// domain from a previous load first.
        /// </summary>
        public override TestEngineResult Load()
        {
            Unload();
            TestDomain = _domainManager.CreateDomain(TestPackage);
            return base.Load();
        }

        /// <summary>
        /// Unload any loaded TestPackage as well as the application domain.
        /// </summary>
        public override void Unload()
        {
            if (TestDomain is not null)
            {
                DomainManager.Unload(TestDomain);
                TestDomain = null;
            }

            ClearLoadedDriver();
        }
    }
}
#endif
