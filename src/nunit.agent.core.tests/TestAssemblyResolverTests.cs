// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

#if NETCOREAPP
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using NUnit.Framework;

namespace NUnit.Engine.Internal
{
    [TestFixture]
    public class TestAssemblyResolverTests
    {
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
