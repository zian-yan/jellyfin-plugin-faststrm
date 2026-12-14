using System;
using System.Collections.Generic;
using System.Text;
using FastSTRM.Common;
using FastSTRM.Configuration;
using MediaBrowser.Controller.Entities;

namespace FastSTRM.Playback;

internal static class StrmDirectRedirect
{
    internal const string SkipDisabled = "disabled";

    internal const string SkipAudioDisabled = "audio-disabled";

    internal const string SkipLiveStream = "live-stream";

    internal const string SkipNotStatic = "not-static";

    internal const string SkipBlacklisted = "blacklisted";

    internal const string SkipNotStrm = "not-strm";

    internal const string SkipLibraryPrefix = "library-prefix";

    internal const string SkipNoUrl = "no-url";

    internal const string SkipInvalidUrl = "invalid-url";

    internal const string SkipSelfTarget = "self-target";

    internal const string SkipManifest = "manifest";

    internal const string SkipRewrite = "rewrite";

    internal const string Applied = "redirect";

    private const string RewriteSeparator = "=>";

    private static readonly char[] NewLineSeparators = { '\r', '\n' };

    private static readonly char[] PrefixSeparators = { '\r', '\n', ';' };

    internal readonly record struct Settings(
        bool Enabled,
        bool IncludeAudio,
        bool IncludeManifest,
        bool Follow302,
        int TimeoutSeconds,
        bool RequireRange,
        string[] ClientBlacklist,
        string[] LibraryPrefixes,
        UrlRewrite[] UrlRewrites,
        bool PublishResolvedUrl = false,
        bool Proxy = false,
        bool RequireStatic = false)
    {
        internal static Settings Disabled { get; } = new(
            false,
            false,
            false,
            false,
            PluginConfiguration.DefaultStrmDirectRedirectTimeoutSeconds,
            false,
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<UrlRewrite>());
    }

    internal readonly record struct UrlRewrite(string From, string To);

    internal static Settings FromConfiguration(PluginConfiguration? configuration)
    {
        if (configuration is null)
        {
            return Settings.Disabled;
        }

        return new Settings(
            configuration.EnableStrmDirectRedirect,
            configuration.StrmDirectRedirectIncludeAudio,
            configuration.StrmDirectRedirectIncludeManifest,
            configuration.StrmDirectRedirectFollow302,
            configuration.GetStrmDirectRedirectTimeoutSeconds(),
            configuration.StrmDirectRedirectRequireRange,
            LiveTvDirectPlay.ParseBlacklist(configuration.StrmDirectRedirectClientBlacklist),
            ParsePrefixes(configuration.StrmDirectRedirectLibraryPrefixes),
            ParseRewrites(configuration.StrmDirectRedirectUrlRewrites),
            configuration.StrmDirectRedirectPublishResolvedUrl,
            configuration.StrmDirectRedirectProxy,
            configuration.StrmDirectRedirectRequireStatic);
    }

    internal static bool TryBuild(
        BaseItem? item,
        string? client,
        bool isAudio,
        bool isStatic,
        bool hasLiveStreamId,
        string? requestHost,
        Settings settings,
        out string location,
        out string reason)
    {
        location = string.Empty;
        reason = SkipDisabled;

        if (!settings.Enabled)
        {
            return false;
        }

        if (isAudio && !settings.IncludeAudio)
        {
            reason = SkipAudioDisabled;
            return false;
        }

        if (hasLiveStreamId)
        {
            reason = SkipLiveStream;
            return false;
        }

        // MediaWarp matches any stream/original request for a strm item, not only static=true ones. A client
        // that asks without static=true used to fall through to Jellyfin's server-side relay, which pulls the
        // whole remote file and is what made third-party clients load for tens of seconds.
        if (settings.RequireStatic && !isStatic)
        {
            reason = SkipNotStatic;
            return false;
        }

        if (LiveTvDirectPlay.IsListed(client, settings.ClientBlacklist))
        {
            reason = SkipBlacklisted;
            return false;
        }

        if (item is null || !StrmItem.IsStrm(item))
        {
            reason = SkipNotStrm;
            return false;
        }

        if (!MatchesLibraryPrefix(item.Path, settings.LibraryPrefixes))
        {
            reason = SkipLibraryPrefix;
            return false;
        }

        if (!StrmItem.TryReadRemoteUrl(item.Path, out var remoteUrl))
        {
            reason = SkipNoUrl;
            return false;
        }

        if (!TryNormalizeUrl(remoteUrl, out var normalizedUrl))
        {
            reason = SkipInvalidUrl;
            return false;
        }

        if (IsSelfTarget(normalizedUrl, requestHost))
        {
            reason = SkipSelfTarget;
            return false;
        }

        if (!settings.IncludeManifest && LiveTvDirectPlay.IsManifestPath(normalizedUrl))
        {
            reason = SkipManifest;
            return false;
        }

        var rewritten = ApplyRewrites(normalizedUrl, settings.UrlRewrites);
        if (!TryNormalizeUrl(rewritten, out rewritten))
        {
            reason = SkipRewrite;
            return false;
        }

        if (IsSelfTarget(rewritten, requestHost))
        {
            reason = SkipSelfTarget;
            return false;
        }

        location = rewritten;
        reason = Applied;
        return true;
    }

    /// <summary>
    /// Resolves the version item a stream request targets. Jellyfin serves the alternate versions of one
    /// item through the primary item's stream route plus <c>mediaSourceId</c>; using the primary item's
    /// <c>.strm</c> path there would play the first version for every version.
    /// </summary>
    internal static BaseItem ResolvePlaybackItem(
        BaseItem item,
        string? mediaSourceId,
        Func<Guid, BaseItem?> resolveItem)
    {
        if (!Guid.TryParse(mediaSourceId, out var sourceItemId)
            || sourceItemId == Guid.Empty
            || sourceItemId == item.Id)
        {
            return item;
        }

        return resolveItem(sourceItemId) ?? item;
    }

    internal static bool IsUsableLocation(string? value, string? requestHost)
        => TryNormalizeUrl(value, out var url) && !IsSelfTarget(url, requestHost);

    /// <summary>
    /// Rewrites the URL found in a .strm file into the address that may be published to the client
    /// through <c>PlaybackInfo</c>: normalized, client-side rewrites applied, and never pointing back at
    /// Jellyfin itself.
    /// </summary>
    /// <remarks>
    /// Direct-play clients (Infuse, SenPlayer, VidHub, ...) read <c>MediaSourceInfo.Path</c> and never call
    /// <c>/Videos/{id}/stream</c>, so the 302 filter cannot reach them. This is the address such a client
    /// would fetch; resolving it further (following redirects) is the caller's job.
    /// </remarks>
    internal static bool TryGetPublishTarget(
        string remoteUrl,
        string? requestHost,
        Settings settings,
        out string url,
        out string reason)
    {
        url = string.Empty;
        reason = SkipInvalidUrl;

        if (!TryNormalizeUrl(remoteUrl, out var normalized))
        {
            return false;
        }

        if (IsSelfTarget(normalized, requestHost))
        {
            reason = SkipSelfTarget;
            return false;
        }

        var rewritten = ApplyRewrites(normalized, settings.UrlRewrites);
        if (!TryNormalizeUrl(rewritten, out rewritten))
        {
            reason = SkipRewrite;
            return false;
        }

        if (IsSelfTarget(rewritten, requestHost))
        {
            reason = SkipSelfTarget;
            return false;
        }

        url = rewritten;
        reason = Applied;
        return true;
    }

    internal static bool TryNormalizeUrl(string? value, out string url)
    {
        url = string.Empty;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > StrmItem.MaxRemoteUrlLength)
        {
            return false;
        }

        for (var i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i]))
            {
                return false;
            }
        }

        var escaped = EscapeIri(trimmed);

        if (!Uri.TryCreate(escaped, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        url = escaped;
        return true;
    }

    private static string EscapeIri(string value)
    {
        StringBuilder? result = null;
        var index = 0;

        while (index < value.Length)
        {
            if (IsSafeUrlCharacter(value[index]))
            {
                result?.Append(value[index]);
                index++;
                continue;
            }

            result ??= new StringBuilder(value.Length).Append(value, 0, index);
            var start = index++;
            while (index < value.Length && !IsSafeUrlCharacter(value[index]))
            {
                index++;
            }

            result.Append(Uri.EscapeDataString(value[start..index]));
        }

        return result?.ToString() ?? value;
    }

    private static bool IsSafeUrlCharacter(char value)
        => value is >= 'a' and <= 'z'
            or >= 'A' and <= 'Z'
            or >= '0' and <= '9'
            || "-._~:/?#[]@!$&'()*+,;=%".IndexOf(value, StringComparison.Ordinal) >= 0;

    private static bool IsSelfTarget(string url, string? requestHost)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return true;
        }

        if (uri.AbsolutePath.StartsWith("/FastStrm", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var isStreamRoute = uri.AbsolutePath.StartsWith("/Videos/", StringComparison.OrdinalIgnoreCase)
                            || uri.AbsolutePath.StartsWith("/Audio/", StringComparison.OrdinalIgnoreCase);

        if (!isStreamRoute || string.IsNullOrWhiteSpace(requestHost))
        {
            return false;
        }

        var expected = requestHost.Trim();
        var actual = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesLibraryPrefix(string? path, string[] prefixes)
    {
        if (prefixes.Length == 0)
        {
            return true;
        }

        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        foreach (var prefix in prefixes)
        {
            if (prefix.Length == 0 || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (path.Length == prefix.Length
                || prefix[^1] is '/' or '\\'
                || path[prefix.Length] is '/' or '\\')
            {
                return true;
            }
        }

        return false;
    }

    private static string ApplyRewrites(string url, UrlRewrite[] rewrites)
    {
        foreach (var rewrite in rewrites)
        {
            if (url.StartsWith(rewrite.From, StringComparison.Ordinal))
            {
                return rewrite.To + url[rewrite.From.Length..];
            }
        }

        return url;
    }

    private static string[] ParsePrefixes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        var parts = value.Split(PrefixSeparators, StringSplitOptions.RemoveEmptyEntries);
        var entries = new List<string>(parts.Length);

        foreach (var part in parts)
        {
            var entry = part.Trim().TrimEnd('\\', '/');
            if (entry.Length > 0 && !entry.StartsWith('#'))
            {
                entries.Add(entry);
            }
        }

        return entries.ToArray();
    }

    private static UrlRewrite[] ParseRewrites(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<UrlRewrite>();
        }

        var lines = value.Split(NewLineSeparators, StringSplitOptions.RemoveEmptyEntries);
        var entries = new List<UrlRewrite>(lines.Length);

        foreach (var line in lines)
        {
            var candidate = line.Trim();
            if (candidate.Length == 0 || candidate[0] == '#')
            {
                continue;
            }

            var separator = candidate.IndexOf(RewriteSeparator, StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var from = candidate[..separator].Trim().TrimEnd('/');
            var to = candidate[(separator + RewriteSeparator.Length)..].Trim().TrimEnd('/');
            if (from.Length > 0 && to.Length > 0)
            {
                entries.Add(new UrlRewrite(from, to));
            }
        }

        return entries.ToArray();
    }
}
