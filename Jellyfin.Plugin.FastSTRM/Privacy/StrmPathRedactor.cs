using System;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;

namespace FastSTRM.Privacy;

internal static class StrmPathRedactor
{
    internal const string FallbackName = "媒体文件";

    private static readonly char[] Separators = { '/', '\\' };

    internal static string RedactForStrm(string? value, BaseItem? item)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        var text = value.Trim();
        if (text.Length == 0)
        {
            return value;
        }

        if (IsHttpUrl(text))
        {
            return TryGetHttpFileName(text, out var fileName) ? fileName : FallbackName;
        }

        if (text.IndexOfAny(Separators) < 0)
        {
            return value;
        }

        if (item?.Path is not null
            && StrmItem.TryReadRemoteUrl(item.Path, out var remoteUrl, out _)
            && IsHttpUrl(remoteUrl)
            && TryGetHttpFileName(remoteUrl, out var mediaName))
        {
            return mediaName;
        }

        return TryGetPathFileName(text, out var pathName) ? pathName : FallbackName;
    }

    private static bool IsHttpUrl(string value)
        => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
           || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetHttpFileName(string url, out string fileName)
    {
        fileName = string.Empty;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        if (uri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
        {
            return false;
        }

        var segment = LastNonEmptySegment(uri.AbsolutePath);
        if (segment.Length == 0)
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(segment);
        }
        catch (Exception)
        {
            return false;
        }

        return TryAcceptFileName(decoded, out fileName);
    }

    private static bool TryGetPathFileName(string path, out string fileName)
        => TryAcceptFileName(LastNonEmptySegment(path), out fileName);

    private static bool TryAcceptFileName(string candidate, out string fileName)
    {
        fileName = string.Empty;

        // Decoded URL segments can smuggle separators or traversal components.
        // Keep only the final component so the visible value is always a plain name.
        var name = LastNonEmptySegment(candidate).Trim();
        if (name.Length == 0 || name == "." || name == "..")
        {
            return false;
        }

        fileName = name;
        return true;
    }

    private static string LastNonEmptySegment(string value)
    {
        var normalized = value.Replace('\\', '/');
        var end = normalized.Length;
        while (end > 0)
        {
            var start = normalized.LastIndexOf('/', end - 1);
            var segment = normalized.Substring(start + 1, end - start - 1).Trim();
            if (segment.Length > 0)
            {
                return segment;
            }

            end = start;
        }

        return string.Empty;
    }
}
