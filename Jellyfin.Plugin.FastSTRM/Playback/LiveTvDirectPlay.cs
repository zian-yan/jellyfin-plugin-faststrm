using System;
using System.Collections.Generic;
using FastSTRM.Configuration;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace FastSTRM.Playback;

internal static class LiveTvDirectPlay
{
    internal const string SkipDisabled = "disabled";

    internal const string SkipBlacklisted = "blacklisted";

    internal const string SkipNotInfinite = "not-infinite";

    internal const string SkipNonHttp = "non-http";

    internal const string SkipLoopback = "loopback";

    internal const string SkipManifest = "manifest";

    internal const string SkipManifestContainer = "manifest-container";

    private static readonly string[] ManifestExtensions = { ".m3u8", ".m3u", ".mpd" };

    private static readonly string[] ManifestContainers = { "hls", "applehttp", "dash" };

    private static readonly char[] BlacklistSeparators = { ',', ';', '\r', '\n' };

    internal readonly record struct Settings(bool Enabled, bool IncludeManifest, bool WebCompat, string[] Blacklist)
    {
        internal static Settings Disabled { get; } = new(false, false, false, Array.Empty<string>());
    }

    internal readonly record struct Attempt(bool Applied, int Count, string Reason, bool RequiredHeadersPresent)
    {
        internal static Attempt Skipped(string reason) => new(false, 0, reason, false);
    }

    internal static Settings FromConfiguration(PluginConfiguration? configuration)
    {
        if (configuration is null)
        {
            return Settings.Disabled;
        }

        return new Settings(
            configuration.EnableLiveTvDirectPlay,
            configuration.LiveTvDirectPlayIncludeManifest,
            configuration.LiveTvDirectPlayWebCompat,
            ParseBlacklist(configuration.LiveTvDirectPlayClientBlacklist));
    }

    internal static string[] ParseBlacklist(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        var parts = value.Split(BlacklistSeparators, StringSplitOptions.RemoveEmptyEntries);
        var entries = new List<string>(parts.Length);

        foreach (var part in parts)
        {
            var entry = part.Trim();
            if (entry.Length > 0)
            {
                entries.Add(entry);
            }
        }

        return entries.ToArray();
    }

    internal static bool IsLiveTvChannel(BaseItem? item)
        => item is LiveTvChannel && item.MediaType == MediaType.Video;

    internal static bool IsListed(string? client, string[] blacklist)
    {
        if (string.IsNullOrWhiteSpace(client) || blacklist.Length == 0)
        {
            return false;
        }

        foreach (var entry in blacklist)
        {
            if (client.Contains(entry, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsWebClient(string? client)
        => !string.IsNullOrWhiteSpace(client)
           && (client.Contains("Jellyfin Web", StringComparison.OrdinalIgnoreCase)
               || client.Contains("Emby Web", StringComparison.OrdinalIgnoreCase));

    internal static bool IsManifestPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var candidate = Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri.AbsolutePath : path;

        foreach (var extension in ManifestExtensions)
        {
            if (candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsManifestContainer(string? container)
    {
        if (string.IsNullOrWhiteSpace(container))
        {
            return false;
        }

        foreach (var part in container.Split(','))
        {
            var value = part.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            foreach (var manifest in ManifestContainers)
            {
                if (value.Equals(manifest, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsEligible(MediaSourceInfo? source, out string reason)
    {
        reason = SkipNotInfinite;

        if (source is null || !source.IsInfiniteStream)
        {
            return false;
        }

        if (source.Protocol != MediaProtocol.Http)
        {
            reason = SkipNonHttp;
            return false;
        }

        if (!Uri.TryCreate(source.Path, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            reason = SkipNonHttp;
            return false;
        }

        if (uri.IsLoopback || string.IsNullOrEmpty(uri.Host))
        {
            reason = SkipLoopback;
            return false;
        }

        reason = "eligible";
        return true;
    }

    internal static void Apply(MediaSourceInfo source)
    {
        source.RequiresOpening = false;
        source.RequiresClosing = false;
        source.RequiresLooping = false;
        source.OpenToken = null;
        source.SupportsDirectPlay = true;
    }

    internal static void ApplyWebCompat(MediaSourceInfo source)
    {
        source.IsRemote = false;
        source.Container = "hls";
    }

    internal static Attempt TryApply(IReadOnlyList<MediaSourceInfo>? sources, Settings settings, string? client)
    {
        if (!settings.Enabled)
        {
            return Attempt.Skipped(SkipDisabled);
        }

        if (IsListed(client, settings.Blacklist))
        {
            return Attempt.Skipped(SkipBlacklisted);
        }

        if (sources is null || sources.Count == 0)
        {
            return Attempt.Skipped("no-source");
        }

        var web = settings.WebCompat && IsWebClient(client);
        var applied = 0;
        var requiredHeaders = false;
        var reason = SkipNotInfinite;

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];

            if (!IsEligible(source, out var sourceReason))
            {
                reason = sourceReason;
                continue;
            }

            if (web)
            {
                ApplyWebCompat(source);
                applied++;
                reason = "web-compat";
                continue;
            }

            if (IsManifestContainer(source.Container))
            {
                reason = SkipManifestContainer;
                continue;
            }

            if (!settings.IncludeManifest && IsManifestPath(source.Path))
            {
                reason = SkipManifest;
                continue;
            }

            if (source.RequiredHttpHeaders is { Count: > 0 })
            {
                requiredHeaders = true;
            }

            Apply(source);
            applied++;
            reason = "direct";
        }

        return new Attempt(applied > 0, applied, reason, requiredHeaders);
    }

    internal static string? DescribeClient(string? clientHeader, string? userAgent)
        => string.IsNullOrWhiteSpace(clientHeader) ? userAgent : clientHeader;

    internal static string? DescribeClient(Microsoft.AspNetCore.Http.IHeaderDictionary headers)
    {
        if (headers is null)
        {
            return null;
        }

        var clients = FastSTRM.AccessControl.ClientIdentity.Collect(headers);
        return clients.Count > 0 ? clients[0] : null;
    }
}
