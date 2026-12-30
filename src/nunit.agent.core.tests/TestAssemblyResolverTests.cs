// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETCOREAPP
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using NUnit.Common;
using NUnit.Framework;

namespace NUnit.Engine.Internal
{
    [TestFixture]
    public class TestAssemblyResolverTests
    {
        [TestCase("Microsoft.WindowsDesktop.App", "System.Windows.Forms", typeof(WindowsDesktopStrategy))]
        [TestCase("Microsoft.AspNetCore.App", "Microsoft.AspNetCore.Components", typeof(AspNetCoreStrategy))]
        [Platform("Win")]
        public void AdditionalRuntimeAssembliesMatchProcessArchitecture(string runtimeName, string assemblyName, Type strategyType)
        {
            // The runtime assembly must come from the runtime for the current process bitness.
            var version = new Version(Environment.Version.Major, Environment.Version.Minor, 0, 0);
            if (!DotNet.FindBestRuntime(version, runtimeName, !Environment.Is64BitProcess, out DotNet.RuntimeInfo? runtime))
                Assert.Ignore($"{runtimeName} is not installed for the current process architecture.");

            string expected = Path.Combine(runtime!.Path, runtime.Version.ToString(), assemblyName + ".dll");
            Assert.That(expected, Does.Exist);

            var context = new AssemblyLoadContext("AdditionalRuntimeArchitecture", isCollectible: true);
            object? previousBaseDirectory = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
            try
            {
                using var resolver = new TestAssemblyResolver(context, typeof(TestAssemblyResolverTests).Assembly.Location);
                var strategy = resolver.ResolutionStrategies.Single(candidate => candidate.GetType() == strategyType);
                var name = new AssemblyName(assemblyName) { Version = version };

                Assert.That(strategy.TryToResolve(context, name, out var assembly), Is.True);
                Assert.That(assembly!.Location, Is.EqualTo(expected).IgnoreCase);
            }
            finally
            {
                context.Unload();
                AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", previousBaseDirectory);
            }
        }

        // NuGet uses lower case for package folders. The library name in deps.json keeps the case
        // of the package id, so it finds the folder only if the file system ignores case.
        [Test]
        public void ResolvesPackageAssemblyFromPathInDepsFile()
        {
            string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string assemblyPath = Path.Combine(directory, "probe.dll");
            File.Copy(typeof(TestAssemblyResolverTests).Assembly.Location, assemblyPath);

            // The path differs from the name by more than case, so that the test is useful on Windows too.
            string packages = Path.Combine(directory, "packages");
            string libraryDirectory = Path.Combine(packages, "folder.of.package", "1.0.0", "lib", "net8.0");
            Directory.CreateDirectory(libraryDirectory);
            string libraryPath = Path.Combine(libraryDirectory, "Some.Library.dll");
            File.Copy(typeof(TestAttribute).Assembly.Location, libraryPath);

            File.WriteAllText(Path.ChangeExtension(assemblyPath, ".deps.json"), """
                {
                  "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0", "signature": "" },
                  "targets": {
                    ".NETCoreApp,Version=v8.0": {
                      "Some.Package/1.0.0": { "runtime": { "lib/net8.0/Some.Library.dll": {} } }
                    }
                  },
                  "libraries": {
                    "Some.Package/1.0.0": { "type": "package", "serviceable": true, "sha512": "", "path": "folder.of.package/1.0.0" }
                  }
                }
                """);

            var context = new AssemblyLoadContext("PackagePath", isCollectible: true);
            string? previousPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
            try
            {
                Environment.SetEnvironmentVariable("NUGET_PACKAGES", packages);
                var strategy = new RuntimeLibrariesStrategy(context, assemblyPath);

                Assert.That(strategy.TryToResolve(context, new AssemblyName("Some.Library"), out var assembly), Is.True);
                Assert.That(Path.GetFullPath(assembly!.Location), Is.EqualTo(libraryPath));
            }
            finally
            {
                Environment.SetEnvironmentVariable("NUGET_PACKAGES", previousPackages);
                context.Unload();
            }
        }

        // Use a native library already provided by the running .NET runtime so
        // the test does not require a native compiler or a checked-in binary.
        [Test]
        public void ResolvesNativeRuntimeAssetsOnlyWhileSubscribed()
        {
            string directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string assemblyPath = Path.Combine(directory, "probe.dll");
            File.Copy(typeof(TestAssemblyResolverTests).Assembly.Location, assemblyPath);

            string extension = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".dll"
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? ".dylib" : ".so";
            string prefix = extension == ".dll" ? string.Empty : "lib";
            string runtimeLibrary = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), prefix + "hostpolicy" + extension);
            string first = prefix + "nunit_native_" + Guid.NewGuid().ToString("N") + extension;
            string second = prefix + "nunit_native_" + Guid.NewGuid().ToString("N") + extension;
            string rid = RuntimeInformation.RuntimeIdentifier;
            string relativeDirectory = $"runtimes/{rid}/native";
            string nativeDirectory = Path.Combine(directory, relativeDirectory);
            Directory.CreateDirectory(nativeDirectory);
            File.Copy(runtimeLibrary, Path.Combine(nativeDirectory, first));
            File.Copy(runtimeLibrary, Path.Combine(nativeDirectory, second));

            File.WriteAllText(Path.ChangeExtension(assemblyPath, ".deps.json"), $$"""
                {
                  "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0", "signature": "" },
                  "targets": {
                    ".NETCoreApp,Version=v8.0": {
                      "probe/1.0.0": {
                        "runtime": { "probe.dll": {} },
                        "runtimeTargets": {
                          "{{relativeDirectory}}/{{first}}": { "rid": "{{rid}}", "assetType": "native" },
                          "{{relativeDirectory}}/{{second}}": { "rid": "{{rid}}", "assetType": "native" }
                        }
                      }
                    }
                  },
                  "libraries": { "probe/1.0.0": { "type": "project", "serviceable": false, "sha512": "" } }
                }
                """);

            var requestingAssembly = typeof(TestAssemblyResolverTests).Assembly;
            var context = AssemblyLoadContext.GetLoadContext(requestingAssembly).ShouldNotBeNull();
            object? previousBaseDirectory = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
            IntPtr handle = IntPtr.Zero;
            try
            {
                Assert.That(NativeLibrary.TryLoad(first, requestingAssembly, null, out handle), Is.False);
                using (var resolver = new TestAssemblyResolver(context, assemblyPath))
                {
                    Assert.That(NativeLibrary.TryLoad(first, requestingAssembly, null, out handle), Is.True);
                    Assert.That(handle, Is.Not.EqualTo(IntPtr.Zero));
                }

                NativeLibrary.Free(handle);
                handle = IntPtr.Zero;
                Assert.That(NativeLibrary.TryLoad(second, requestingAssembly, null, out handle), Is.False);
            }
            finally
            {
                if (handle != IntPtr.Zero)
                    NativeLibrary.Free(handle);
                AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", previousBaseDirectory);
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
#endif
