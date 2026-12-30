// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.Runtime.Loader;
using Microsoft.Extensions.DependencyModel;
using NUnit.Framework;

namespace NUnit.TestData.LoadContext
{
    [TestFixture]
    public class DefaultContextControl
    {
        [Test]
        public void TestAssemblyUsesDefaultContext()
        {
            Assert.That(AssemblyLoadContext.GetLoadContext(typeof(DefaultContextControl).Assembly),
                Is.SameAs(AssemblyLoadContext.Default));
        }
    }

    [TestFixture]
    public class IsolatedDependencyTests
    {
        [Test]
        public void TestAssemblyCanUseNewerDependency()
        {
            var context = AssemblyLoadContext.GetLoadContext(typeof(IsolatedDependencyTests).Assembly);
            Assert.That(context, Is.Not.SameAs(AssemblyLoadContext.Default));
            Assert.That(typeof(DependencyContext).Assembly.GetName().Version!.Major, Is.EqualTo(10));
            Assert.That(AssemblyLoadContext.GetLoadContext(typeof(DependencyContext).Assembly), Is.SameAs(context));
        }
    }
}
