// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using System.Reflection;
using System.Runtime.Loader;
using NUnit.Framework;

namespace NUnit.TestData.LoadContext
{
    [TestFixture]
    public class AssemblyIdentityTests
    {
        [Test]
        public void TestAssemblyUsesTheDefaultContext()
        {
            Assert.That(AssemblyLoadContext.GetLoadContext(typeof(AssemblyIdentityTests).Assembly),
                Is.SameAs(AssemblyLoadContext.Default));
        }

        [Test]
        public void LoadingTheTestAssemblyByPathReturnsTheSameType()
        {
            var assembly = Assembly.LoadFrom(typeof(AssemblyIdentityTests).Assembly.Location);
            Assert.That(assembly.GetType(typeof(AssemblyIdentityTests).FullName!),
                Is.EqualTo(typeof(AssemblyIdentityTests)));
        }
    }
}
