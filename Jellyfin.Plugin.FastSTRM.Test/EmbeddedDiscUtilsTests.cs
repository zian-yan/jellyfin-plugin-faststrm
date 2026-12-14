using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Threading;
using Xunit;

namespace FastSTRM.Test;

public class EmbeddedDiscUtilsTests
{
    private static readonly string[] AssemblyNames =
    {
        "DiscUtils.Core",
        "DiscUtils.Streams",
        "DiscUtils.Iso9660",
        "DiscUtils.Udf"
    };

    private static string FixturePath
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", "bluray-fixture.iso");

    [Fact]
    public void EveryBundledAssembly_HasAnEmbeddedCompressedResource()
    {
        var assembly = typeof(Plugin).Assembly;

        foreach (var name in AssemblyNames)
        {
            using var resource = assembly.GetManifestResourceStream("FastSTRM.EmbeddedAssemblies." + name + ".dll.br");
            Assert.NotNull(resource);
        }
    }

    [Fact]
    public void IsoReader_WorksFromACopyOfTheSingleDll()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-embedded-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var pluginPath = Path.Combine(directory, "FastSTRM.dll");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "FastSTRM.dll"), pluginPath);

        var context = new IsolatedPluginContext();
        try
        {
            var pluginAssembly = context.LoadFromAssemblyPath(pluginPath);
            var image = OpenFixture(pluginAssembly);
            try
            {
                var playlist = GetProperty(image, "Playlist");
                Assert.Equal("00000.MPLS", GetProperty(playlist, "Name"));

                foreach (var name in AssemblyNames)
                {
                    var assembly = context.LoadFromAssemblyName(new AssemblyName(name));
                    Assert.Equal(name, assembly.GetName().Name);
                    Assert.Equal(string.Empty, assembly.Location);
                }
            }
            finally
            {
                (image as IDisposable)?.Dispose();
            }
        }
        finally
        {
            context.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void Resolver_DoesNotClaimUnrelatedAssemblies()
    {
        var context = new IsolatedPluginContext();
        context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "FastSTRM.dll"));
        try
        {
            Assert.Throws<FileNotFoundException>(
                () => context.LoadFromAssemblyName(new AssemblyName("FastSTRM.NotAnEmbeddedAssembly")));
        }
        finally
        {
            context.Unload();
        }
    }

    private static object OpenFixture(Assembly pluginAssembly)
    {
        var sourceType = pluginAssembly.GetType("FastSTRM.Probing.Iso.FileIsoByteSource", throwOnError: true)!;
        var source = sourceType.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            new[] { typeof(string) },
            modifiers: null)!.Invoke(new object[] { FixturePath });

        try
        {
            var readerType = pluginAssembly.GetType("FastSTRM.Probing.Iso.IsoImageReader", throwOnError: true)!;
            var open = readerType.GetMethod("Open", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
            try
            {
                return open.Invoke(null, new object?[] { source, null, CancellationToken.None })
                    ?? throw new InvalidOperationException("IsoImageReader.Open returned null.");
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
        catch
        {
            (source as IDisposable)?.Dispose();
            throw;
        }
    }

    private static object GetProperty(object instance, string name)
    {
        var property = instance.GetType().GetProperty(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property?.GetValue(instance)
            ?? throw new InvalidOperationException($"Property {name} was not found on {instance.GetType()}.");
    }

    private sealed class IsolatedPluginContext : AssemblyLoadContext
    {
        internal IsolatedPluginContext()
            : base("FastSTRM.IsolatedTest", isCollectible: true)
        {
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is null
                || assemblyName.Name.StartsWith("DiscUtils.", StringComparison.Ordinal))
            {
                return null;
            }

            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }
    }
}
