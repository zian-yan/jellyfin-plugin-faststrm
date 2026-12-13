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

/// <summary>
/// Turns a Live TV channel's media source into a "client fetches the upstream URL itself" source.
/// <para>
/// This is the Jellyfin equivalent of MediaInfoKeeper's Harmony postfix on Emby's
/// SetDeviceSpecificData: the tuner host already puts the upstream <c>http(s)</c> URL in
/// <see cref="MediaSourceInfo.Path"/>, but marks the source <c>RequiresOpening</c> (and
/// <c>SupportsDirectPlay = false</c> whenever the tuner is limited or looping). Clearing those
/// flags makes PlaybackInfo stop opening a server-side live stream, so no transcoding URL is
/// synthesised and the client talks to the origin directly.
/// </para>
/// <para>
/// Jellyfin needs no IL patching for this: every item, Live TV included, resolves through
/// <see cref="MediaBrowser.Controller.MediaEncoding.IMediaSourceManager.GetPlaybackMediaSources"/>,
/// which this plugin already decorates.
/// </para>
/// </summary>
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

    /// <summary>
    /// Settings snapshot for one playback request. Kept as a plain value so the decision logic
    /// stays pure and unit-testable.
    /// </summary>
    internal readonly record struct Settings(bool Enabled, bool IncludeManifest, bool WebCompat, string[] Blacklist)
    {
        internal static Settings Disabled { get; } = new(false, false, false, Array.Empty<string>());
    }

    /// <summary>
    /// Outcome of one attempt, carrying just enough context for the caller to log.
    /// </summary>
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

    /// <summary>
    /// Live TV only, and TV channels only: radio channels are negotiated through the audio
    /// pipeline, which is outside the scope of this switch.
    /// </summary>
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

    /// <summary>
    /// Browsers are handled by their own branch: they cannot play raw MPEG-TS and, when the page
    /// is served over HTTPS, cannot fetch a plain-HTTP origin.
    /// </summary>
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

        // Use the URI path so a query string (tokens, signatures) cannot hide the extension.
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

    /// <summary>
    /// The source must be a live, remote, absolute http(s) byte stream. Requiring
    /// <see cref="MediaSourceInfo.IsInfiniteStream"/> keeps the rewrite on the tuner-provided
    /// dynamic source and off the static placeholder that Jellyfin filters out anyway.
    /// </summary>
    internal static bool IsEligibleSource(MediaSourceInfo? source)
        => IsEligible(source, out _);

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

    /// <summary>
    /// Rewrites a native-client source into a direct-play source. Mirrors MediaInfoKeeper:
    /// only the "open a server-side stream" contract is removed, everything else (path, protocol,
    /// remote flag, container, headers) is left untouched.
    /// </summary>
    internal static void Apply(MediaSourceInfo source)
    {
        source.RequiresOpening = false;
        source.RequiresClosing = false;
        source.RequiresLooping = false;
        source.OpenToken = null;
        source.SupportsDirectPlay = true;
    }

    /// <summary>
    /// Browser branch, deliberately NOT the Emby verbatim hack.
    /// <para>
    /// MediaInfoKeeper sets <c>IsRemote = false</c> + <c>Container = "hls"</c> so that Emby Web
    /// keeps the source as a candidate. In Jellyfin the two fields mean something different:
    /// <c>IsRemote = false</c> re-enables the bitrate limit and sidesteps
    /// <c>PermissionKind.ForceRemoteSourceTranscoding</c>, while <c>Container = "hls"</c> makes
    /// StreamBuilder treat the source as a manifest (<c>ManifestContainers = "hls,applehttp,dash"</c>)
    /// and therefore refuse DirectPlay. That is exactly what a browser needs, so the branch keeps
    /// the server-side HLS path instead of handing the browser an unplayable URL.
    /// </para>
    /// <c>RequiresOpening</c> is intentionally left alone: the web client asks the server to open
    /// the stream and plays the resulting HLS URL.
    /// </summary>
    internal static void ApplyWebCompat(MediaSourceInfo source)
    {
        source.IsRemote = false;
        source.Container = "hls";
    }

    /// <summary>
    /// Applies the policy to every eligible source of a Live TV channel.
    /// </summary>
    /// <param name="sources">Sources returned by the native media source manager.</param>
    /// <param name="settings">Configuration snapshot.</param>
    /// <param name="client">Client name taken from <c>X-Emby-Client</c> (may be null).</param>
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

    /// <summary>
    /// Best-effort client name for the blacklist and the browser branch.
    /// </summary>
    internal static string? DescribeClient(string? clientHeader, string? userAgent)
        => string.IsNullOrWhiteSpace(clientHeader) ? userAgent : clientHeader;
}
