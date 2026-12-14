using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace FastSTRM.Common;

/// <summary>
/// Loads the DiscUtils assemblies that are embedded as compressed resources in FastSTRM.dll.
/// This type must not reference any DiscUtils type: registration has to be possible before
/// the runtime starts resolving dependencies of the ISO reader.
/// </summary>
internal static class EmbeddedDiscUtils
{
    private const string ResourcePrefix = "FastSTRM.EmbeddedAssemblies.";

    private const string ResourceSuffix = ".dll.br";

    private static readonly string[] AssemblyNames =
    {
        "DiscUtils.Core",
        "DiscUtils.Streams",
        "DiscUtils.Iso9660",
        "DiscUtils.Udf"
    };

    private static readonly object Gate = new();

    private static readonly Dictionary<string, Assembly> Loaded = new(StringComparer.OrdinalIgnoreCase);

    private static AssemblyLoadContext? _context;

    // FastSTRM is a library, but the plugin is the application boundary: the initializer makes
    // sure the resolver exists as soon as the plugin assembly is loaded.
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Initialize()
    {
        Register();
    }
#pragma warning restore CA2255

    /// <summary>
    /// Installs the resolver on the load context that owns FastSTRM. Calling this more than once
    /// is harmless; it is also invoked from the plugin startup path in addition to the module
    /// initializer so that assembly resolution does not depend on when the first ISO type is JITted.
    /// </summary>
    internal static void Register()
    {
        lock (Gate)
        {
            if (_context is not null)
            {
                return;
            }

            var context = AssemblyLoadContext.GetLoadContext(typeof(EmbeddedDiscUtils).Assembly)
                ?? AssemblyLoadContext.Default;
            context.Resolving += OnResolving;
            _context = context;
        }
    }

    private static Assembly? OnResolving(AssemblyLoadContext context, AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (name is null || Array.IndexOf(AssemblyNames, name) < 0)
        {
            return null;
        }

        lock (Gate)
        {
            if (Loaded.TryGetValue(name, out var existing))
            {
                return existing;
            }

            var resourceName = ResourcePrefix + name + ResourceSuffix;
            var owner = typeof(EmbeddedDiscUtils).Assembly;
            using var resource = owner.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException(
                    $"FastSTRM is missing its embedded '{name}' assembly ({resourceName}). Reinstall the plugin.");
            using var brotli = new BrotliStream(resource, CompressionMode.Decompress);
            using var buffer = new MemoryStream();
            brotli.CopyTo(buffer);
            buffer.Position = 0;

            var assembly = context.LoadFromStream(buffer);
            Loaded[name] = assembly;
            return assembly;
        }
    }
}
