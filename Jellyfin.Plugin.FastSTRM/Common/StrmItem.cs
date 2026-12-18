using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MediaBrowser.Controller.Entities;

namespace FastSTRM.Common;

internal static class StrmItem
{
    private const string StrmSuffix = ".strm";

    private const string ProbeUnsupportedExtension = ".iso";

    private const int MaxCachedEntries = 8192;

    internal const int MaxRemoteUrlLength = 8192;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly Bucket[] Cache = CreateBuckets();

    private sealed class Bucket
    {
        public readonly Dictionary<string, StrmFileEntry> Entries = new(PathComparer);
    }

    private static Bucket[] CreateBuckets()
    {
        var buckets = new Bucket[256];
        for (var i = 0; i < buckets.Length; i++)
        {
            buckets[i] = new Bucket();
        }

        return buckets;
    }

    private static Bucket ForPath(string path) => Cache[(uint)PathComparer.GetHashCode(path) % Cache.Length];

    internal static void Invalidate(string path)
    {
        var bucket = ForPath(path);
        lock (bucket)
        {
            bucket.Entries.Remove(path);
        }
    }

    public static bool IsStrm(BaseItem item)
        => item.Path is not null
           && item.Path.EndsWith(StrmSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool HasStreamInfo(BaseItem item)
        => item.RunTimeTicks is > 0;

    public static bool IsProbeUnsupported(BaseItem item)
        => IsIsoImage(item);

        public static bool IsIsoImage(BaseItem item)
    {
        if (!IsStrm(item))
        {
            return false;
        }

        var path = item.Path!;

        if (HasProbeUnsupportedExtension(path))
        {
            return true;
        }

        return TryGetEntry(path, out var entry) && entry.ProbeUnsupported;
    }

    public static bool TryReadRemoteUrl(string? path, out string url)
        => TryReadRemoteUrl(path, out url, out _);

    public static bool TryReadRemoteUrl(string? path, out string url, out long length)
    {
        url = string.Empty;
        length = 0;

        if (!TryGetEntry(path, out var entry))
        {
            return false;
        }

        length = entry.Length;

        if (entry.Url is null)
        {
            return false;
        }

        url = entry.Url;
        return true;
    }

    public static bool TryGetLength(string? path, out long length)
    {
        length = 0;

        if (!TryGetEntry(path, out var entry))
        {
            return false;
        }

        length = entry.Length;
        return true;
    }

    public static string? GetRemoteContainer(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var extension = Path.GetExtension(uri.AbsolutePath);
        return extension.Length > 1 ? extension[1..].ToLowerInvariant() : null;
    }

    private static bool TryGetEntry(string? path, out StrmFileEntry entry)
    {
        entry = default;

        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var bucket = ForPath(path);
        lock (bucket)
        {
            var entries = bucket.Entries;
            var found = entries.TryGetValue(path, out var cached);
            if (found && DateTime.UtcNow.Ticks - cached.CachedAtTicks < CacheTtl.Ticks)
            {
                entry = cached;
                return true;
            }

            entries.Remove(path);
            return TryRefresh(path, found ? cached : null, out entry);
        }
    }

    private static bool TryRefresh(string path, StrmFileEntry? cached, out StrmFileEntry entry)
    {
        entry = default;

        long length;
        long lastWriteTicks;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return false;
            }

            length = info.Length;
            lastWriteTicks = info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception)
        {
            return false;
        }

        if (cached is not null && cached.Value.Length == length && cached.Value.LastWriteTicks == lastWriteTicks)
        {
            entry = cached.Value with { CachedAtTicks = DateTime.UtcNow.Ticks };
            Store(path, entry);
            return true;
        }

        var readSucceeded = TryReadFirstHttpUrl(path, out var url);
        entry = new StrmFileEntry(
            url,
            length,
            lastWriteTicks,
            DateTime.UtcNow.Ticks,
            IsProbeUnsupportedUrl(url));

        // Keep the known length available, but retry a failed read even if the file's metadata is unchanged.
        if (readSucceeded)
        {
            Store(path, entry);
        }

        return true;
    }

    private static void Store(string path, StrmFileEntry entry)
    {
        // Called under the path bucket lock. Evict only the oldest local entry.
        var entries = ForPath(path).Entries;
        if (entries.Count >= MaxCachedEntries / Cache.Length)
        {
            string? oldest = null;
            long ticks = long.MaxValue;
            foreach (var pair in entries)
            {
                if (pair.Value.CachedAtTicks < ticks)
                {
                    ticks = pair.Value.CachedAtTicks;
                    oldest = pair.Key;
                }
            }

            entries.Remove(oldest!);
        }

        entries[path] = entry;
    }

    private static bool TryReadFirstHttpUrl(string path, out string? url)
    {
        url = null;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            var consumed = 0;
            var totalBudget = checked(MaxRemoteUrlLength * 16);
            for (var i = 0; i < 10; i++)
            {
                var line = ReadLineBounded(reader, MaxRemoteUrlLength, ref consumed, totalBudget, out var exceeded);
                if (line is null)
                {
                    break;
                }

                if (exceeded)
                {
                    // An oversized line is not a successful read: returning true here
                    // cached a null URL for an unchanged file and made the item
                    // unplayable until the cache entry expired.
                    return false;
                }

                line = line.Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                if (line.Length > MaxRemoteUrlLength)
                {
                    return false;
                }

                if (Uri.TryCreate(line, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    url = line;
                }

                break;
            }

            return true;
        }
        catch (Exception)
        {
            url = null;
            return false;
        }
    }

    private static string? ReadLineBounded(
        StreamReader reader,
        int maxCharacters,
        ref int consumed,
        int totalBudget,
        out bool exceeded)
    {
        exceeded = false;
        var line = new StringBuilder();
        while (true)
        {
            var value = reader.Read();
            if (value < 0)
            {
                return line.Length == 0 ? null : line.ToString();
            }

            consumed++;
            if (consumed > totalBudget)
            {
                exceeded = true;
                return null;
            }

            var character = (char)value;
            if (character == '\r')
            {
                if (reader.Peek() == '\n')
                {
                    reader.Read();
                    consumed++;
                }

                return line.ToString();
            }

            if (character == '\n')
            {
                return line.ToString();
            }

            if (line.Length >= maxCharacters)
            {
                exceeded = true;
                return null;
            }

            line.Append(character);
        }
    }

    private static bool IsProbeUnsupportedUrl(string? url)
        => url is not null
           && Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && uri.AbsolutePath.EndsWith(ProbeUnsupportedExtension, StringComparison.OrdinalIgnoreCase);

    private static bool HasProbeUnsupportedExtension(string path)
    {
        var name = path[..^StrmSuffix.Length];
        return name.EndsWith(ProbeUnsupportedExtension, StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct StrmFileEntry(
        string? Url,
        long Length,
        long LastWriteTicks,
        long CachedAtTicks,
        bool ProbeUnsupported);
}
