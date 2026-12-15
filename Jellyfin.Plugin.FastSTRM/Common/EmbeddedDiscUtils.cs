using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace FastSTRM.Common;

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



#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Initialize()
    {
        Register();
    }
#pragma warning restore CA2255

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
