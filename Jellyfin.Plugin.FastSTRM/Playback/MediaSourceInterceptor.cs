using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Configuration;
using FastSTRM.Probing;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

public sealed class MediaSourceInterceptor : IMediaSourceManager, IDisposable
{
    private const int MaxWarnedItems = 8192;

    private const int MaxTrackedAccelerations = 8192;

    private const int MaxTrackedPlaybackCalls = 8192;

    private static readonly TimeSpan AccelerationLogInterval = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan PlaybackCallWindow = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PublishResolveTimeout = TimeSpan.FromSeconds(2);

    private readonly IMediaSourceManager _inner;
    private readonly ILogger<MediaSourceInterceptor> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly PlaybackPolicyResolver _policyResolver;
    private readonly RemoteSizeService _remoteSize;
    private readonly ILibraryManager _libraryManager;

    private readonly ConcurrentDictionary<Guid, long> _lastAccelerationLoggedTicks = new();

    private int _accelerationLogCount;

    private readonly ConcurrentDictionary<Guid, PlaybackCall> _playbackCalls = new();

    private int _playbackCallCount;

    private readonly bool _disposeInner;

    private readonly MarkerSet<Guid> _warned = new(MaxWarnedItems);

    private readonly MarkerSet<Guid> _publishApplied = new(MaxWarnedItems);

    private readonly MarkerSet<Guid> _publishFallbackLogged = new(MaxWarnedItems);

    private readonly MarkerSet<Guid> _directPlayForced = new(MaxWarnedItems);

    private readonly MarkerSet<Guid> _subtitleBlocked = new(MaxWarnedItems);

    private readonly MarkerSet<Guid> _liveTvApplied = new(MaxWarnedItems);

    private readonly MarkerSet<Guid> _liveTvHeaderWarned = new(MaxWarnedItems);

    private IHttpContextAccessor? _httpContextAccessor;

    private int _httpContextAccessorResolved;

    public MediaSourceInterceptor(
        IMediaSourceManager inner,
        ILogger<MediaSourceInterceptor> logger,
        IServiceProvider serviceProvider,
        PlaybackPolicyResolver policyResolver,
        RemoteSizeService remoteSize,
        ILibraryManager libraryManager,
        bool disposeInner)
    {
        _inner = inner;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _policyResolver = policyResolver;
        _remoteSize = remoteSize;
        _libraryManager = libraryManager;
        _disposeInner = disposeInner;

        _logger.LogInformation(
            "FastSTRM: MediaSourceInterceptor initialized wrapping {InnerType}",
            inner.GetType().Name);
    }

    public async Task<IReadOnlyList<MediaSourceInfo>> GetPlaybackMediaSources(
        BaseItem item,
        User user,
        bool allowMediaProbe,
        bool enablePathSubstitution,
        CancellationToken cancellationToken)
    {
        var sources = await GetPlaybackMediaSourcesCore(
            item, user, allowMediaProbe, enablePathSubstitution, cancellationToken)
            .ConfigureAwait(false);

        ApplySubtitleBlock(item, sources);

        return sources;
    }

    private async Task<IReadOnlyList<MediaSourceInfo>> GetPlaybackMediaSourcesCore(
        BaseItem item,
        User user,
        bool allowMediaProbe,
        bool enablePathSubstitution,
        CancellationToken cancellationToken)
    {
        if (LiveTvDirectPlay.IsLiveTvChannel(item))
        {
            var liveSources = await _inner.GetPlaybackMediaSources(
                item, user, allowMediaProbe, enablePathSubstitution, cancellationToken)
                .ConfigureAwait(false);

            ApplyLiveTvDirectPlay(item, liveSources);

            return liveSources;
        }

        if (!StrmItem.IsStrm(item))
        {
            return await _inner.GetPlaybackMediaSources(
                item, user, allowMediaProbe, enablePathSubstitution, cancellationToken)
                .ConfigureAwait(false);
        }

        var startedAt = Stopwatch.GetTimestamp();
        var (call, gapMs) = TrackPlaybackCall(item.Id);

        var (sources, branch) = await ResolveStrmSourcesAsync(
            item, user, allowMediaProbe, enablePathSubstitution, cancellationToken)
            .ConfigureAwait(false);

        LogPlaybackCall(item, call, gapMs, branch, allowMediaProbe, sources, Stopwatch.GetElapsedTime(startedAt));

        return sources;
    }

    private void ApplyLiveTvDirectPlay(BaseItem item, IReadOnlyList<MediaSourceInfo> sources)
    {
        var settings = ResolveLiveTvDirectPlaySettings();
        var client = ResolveClientName();
        var attempt = LiveTvDirectPlay.TryApply(sources, settings, client);

        if (attempt.Applied)
        {
            if (_liveTvApplied.Mark(item.Id))
            {
                _logger.LogInformation(
                    "FastSTRM: Live TV media source rewritten for {Name} (mode={Mode}, sources={SourceCount}, client={Client})",
                    LogSafe.Name(item),
                    attempt.Count,
                    attempt.Reason,
                    LogSafe.Sanitize(client, 48));
            }

            if (attempt.RequiredHeadersPresent && _liveTvHeaderWarned.Mark(item.Id))
            {
                _logger.LogWarning(
                    "FastSTRM: {Name} is now direct-played without its tuner HTTP headers (User-Agent/Referer). An upstream that validates them will reject the client; add the client to the blacklist or disable Live TV direct play",
                    LogSafe.Name(item));
            }

            return;
        }

        if (!string.Equals(attempt.Reason, LiveTvDirectPlay.SkipDisabled, StringComparison.Ordinal))
        {
            _logger.LogDebug(
                "FastSTRM: Live TV direct play skipped for {Name}: {Reason}",
                LogSafe.Name(item),
                attempt.Reason);
        }
    }

    private LiveTvDirectPlay.Settings ResolveLiveTvDirectPlaySettings()
    {
        try
        {
            return LiveTvDirectPlay.FromConfiguration(Plugin.Instance?.Configuration);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to read the Live TV direct play configuration");
            return LiveTvDirectPlay.Settings.Disabled;
        }
    }

    private string? ResolveClientName()
    {
        try
        {
            var request = GetHttpContextAccessor()?.HttpContext?.Request;
            if (request is null)
            {
                return null;
            }

            return LiveTvDirectPlay.DescribeClient(
                request.Headers["X-Emby-Client"].ToString(),
                request.Headers.UserAgent.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to resolve the requesting client for Live TV direct play");
            return null;
        }
    }

    /// <summary>
    /// Hides subtitle streams from clients listed in <c>SubtitleStreamClientBlacklist</c>.
    /// </summary>
    /// <remarks>
    /// Jellyfin extracts embedded subtitles server-side by running ffmpeg against the media URL. For a remote
    /// (.strm) item that means ffmpeg demuxes the remote file up to the last subtitle packet — effectively
    /// pulling most of the file through the server for a few kilobytes of text. With the subtitle streams
    /// gone from <c>PlaybackInfo</c> the client never asks for them; <see cref="SubtitleBlockFilter"/> also
    /// rejects a remembered URL.
    /// </remarks>
    private void ApplySubtitleBlock(BaseItem item, IReadOnlyList<MediaSourceInfo> sources)
    {
        if (sources is null || sources.Count == 0)
        {
            return;
        }

        var settings = SubtitlePolicy.FromConfiguration(Plugin.Instance?.Configuration);
        if (!settings.Enabled)
        {
            return;
        }

        var client = ResolveClientName();
        if (!SubtitlePolicy.ShouldBlock(client, settings))
        {
            return;
        }

        var removed = 0;
        for (var i = 0; i < sources.Count; i++)
        {
            removed += SubtitlePolicy.StripSubtitles(sources[i]);
        }

        if (removed > 0 && _subtitleBlocked.Mark(item.Id))
        {
            _logger.LogInformation(
                "FastSTRM: Hid {Count} subtitle stream(s) of {Name} from {Client}; the server will not extract subtitles for this client",
                removed,
                LogSafe.Name(item),
                LogSafe.Sanitize(client, 48));
        }
    }

    private IHttpContextAccessor? GetHttpContextAccessor()
    {
        if (Volatile.Read(ref _httpContextAccessorResolved) == 0)
        {
            _httpContextAccessor = _serviceProvider.GetService<IHttpContextAccessor>();
            Volatile.Write(ref _httpContextAccessorResolved, 1);
        }

        return _httpContextAccessor;
    }

    private async Task<(IReadOnlyList<MediaSourceInfo> Sources, string Branch)> ResolveStrmSourcesAsync(
        BaseItem item,
        User user,
        bool allowMediaProbe,
        bool enablePathSubstitution,
        CancellationToken cancellationToken)
    {
        if (IsPlaybackReady(item))
        {
            var readySources = await _inner.GetPlaybackMediaSources(
                item, user, allowMediaProbe: false, enablePathSubstitution, cancellationToken)
                .ConfigureAwait(false);

            await ApplyPlaybackTargetAsync(item, readySources, cancellationToken).ConfigureAwait(false);

            LogAccelerationSucceeded(item);
            return (readySources, "ready");
        }

        var hasStreamInfo = StrmItem.HasStreamInfo(item);
        var probeUnsupported = !hasStreamInfo && StrmItem.IsProbeUnsupported(item);
        var policy = _policyResolver.Resolve(user?.Id);

        _policyResolver.RememberPlaybackPolicy(item.Id, user?.Id, policy);

        if (!hasStreamInfo && !policy.SkipProbe && !probeUnsupported)
        {
            _logger.LogDebug(
                "FastSTRM: Unprobed .strm, falling back to the official media probe for {Name} (PolicySource={Source})",
                LogSafe.Name(item),
                policy.Source);

            var probedSources = await _inner.GetPlaybackMediaSources(
                item, user, allowMediaProbe, enablePathSubstitution, cancellationToken)
                .ConfigureAwait(false);

            return (probedSources, "official-probe");
        }

        _logger.LogDebug(
            "FastSTRM: Skipping ffprobe for {Name} (HasStreamInfo={HasStreamInfo}, User={UserId}, PolicySource={Source})",
            LogSafe.Name(item),
            hasStreamInfo,
            user?.Id,
            policy.Source);

        var sizeLookup = _remoteSize.EnsureRemoteSizeAsync(item, CancellationToken.None);

        var sources = await _inner.GetPlaybackMediaSources(
            item, user, allowMediaProbe: false, enablePathSubstitution, cancellationToken)
            .ConfigureAwait(false);

        await ApplyPlaybackTargetAsync(item, sources, cancellationToken).ConfigureAwait(false);

        int? backgroundProbeDelaySeconds = null;
        if (ProbeService.ShouldHandlePlaybackProbe(item, policy, out _))
        {
            backgroundProbeDelaySeconds = policy.BackgroundProbeDelaySeconds;
            ScheduleBackgroundProbe(item, policy, backgroundProbeDelaySeconds.Value);
        }

        WarnIfStreamInfoMissing(item, hasStreamInfo, probeUnsupported, sources, backgroundProbeDelaySeconds);

        _remoteSize.ApplySizeToSources(item, sources);

        _ = ForgetSizeLookupAsync(item, sizeLookup);

        return (sources, hasStreamInfo ? "skip-probe" : "instant-no-probe");
    }

    private async Task ForgetSizeLookupAsync(BaseItem item, Task<long?> lookup)
    {
        try
        {
            await lookup.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                ex,
                "FastSTRM: The background size lookup for {Name} failed",
                LogSafe.Name(item));
        }
    }

    private void LogPlaybackCall(
        BaseItem item,
        int call,
        long gapMs,
        string branch,
        bool allowMediaProbe,
        IReadOnlyList<MediaSourceInfo>? sources,
        TimeSpan elapsed)
    {
        var sourceCount = 0;
        var streamCount = 0;

        if (sources is not null)
        {
            sourceCount = sources.Count;
            for (var i = 0; i < sourceCount; i++)
            {
                streamCount += sources[i].MediaStreams?.Count ?? 0;
            }
        }

        _logger.LogDebug(
            "FastSTRM: 取源 #{Call} {Name} | 距上次 {Gap}ms | 分支 {Branch} | allowMediaProbe={AllowProbe} | RunTimeTicks={RuntimeTicks} | Size={Size} | strm={StrmBytes}B | 源={SourceCount} 流={StreamCount} | 耗时 {Elapsed}ms | item={ItemId}",
            call,
            LogSafe.Name(item),
            gapMs,
            branch,
            allowMediaProbe,
            item.RunTimeTicks,
            item.Size,
            ReadStrmLength(item),
            sourceCount,
            streamCount,
            (long)elapsed.TotalMilliseconds,
            ShortId(item.Id));
    }

    private (int Call, long GapMs) TrackPlaybackCall(Guid itemId)
    {
        if (itemId == Guid.Empty)
        {
            return (1, 0);
        }

        var now = DateTime.UtcNow.Ticks;
        var windowTicks = PlaybackCallWindow.Ticks;

        if (Volatile.Read(ref _playbackCallCount) >= MaxTrackedPlaybackCalls)
        {
            _playbackCalls.Clear();
            Interlocked.Exchange(ref _playbackCallCount, 0);
        }

        while (true)
        {
            if (!_playbackCalls.TryGetValue(itemId, out var previous))
            {
                if (_playbackCalls.TryAdd(itemId, new PlaybackCall(now, 1)))
                {
                    Interlocked.Increment(ref _playbackCallCount);
                    return (1, 0);
                }

                continue;
            }

            var gapTicks = now - previous.UtcTicks;
            var gapMs = gapTicks > 0 ? gapTicks / TimeSpan.TicksPerMillisecond : 0;
            var call = gapTicks >= 0 && gapTicks < windowTicks ? previous.Call + 1 : 1;

            if (_playbackCalls.TryUpdate(itemId, new PlaybackCall(now, call), previous))
            {
                return (call, gapMs);
            }
        }
    }

    private static long? ReadStrmLength(BaseItem item)
    {
        if (string.IsNullOrEmpty(item.Path) || !StrmItem.TryGetLength(item.Path, out var length))
        {
            return null;
        }

        return length;
    }

    private static string ShortId(Guid itemId)
        => itemId == Guid.Empty ? "(empty)" : itemId.ToString("N")[..8];

    private void LogAccelerationSucceeded(BaseItem item)
    {
        if (ShouldLogAcceleration(item.Id))
        {
            _logger.LogDebug("FastSTRM: 加速成功");
        }
    }

    private bool ShouldLogAcceleration(Guid itemId)
    {
        if (itemId == Guid.Empty)
        {
            return true;
        }

        if (Volatile.Read(ref _accelerationLogCount) >= MaxTrackedAccelerations)
        {
            _lastAccelerationLoggedTicks.Clear();
            Interlocked.Exchange(ref _accelerationLogCount, 0);
        }

        var now = DateTime.UtcNow.Ticks;

        if (_lastAccelerationLoggedTicks.TryAdd(itemId, now))
        {
            Interlocked.Increment(ref _accelerationLogCount);
            return true;
        }

        if (!_lastAccelerationLoggedTicks.TryGetValue(itemId, out var previous)
            || now - previous < AccelerationLogInterval.Ticks)
        {
            return false;
        }

        return _lastAccelerationLoggedTicks.TryUpdate(itemId, now, previous);
    }

    private void ScheduleBackgroundProbe(BaseItem item, EffectivePlaybackPolicy policy, int delaySeconds)
        => ProbeService.ScheduleFromScope(_serviceProvider, item, policy, delaySeconds, _logger);

    internal static bool IsPlaybackReady(BaseItem item)
        => StrmItem.HasStreamInfo(item) && !RemoteSizeService.IsRemoteSizeMissing(item);

    internal static void ApplyShortcutTarget(
        BaseItem item,
        IReadOnlyList<MediaSourceInfo> sources,
        Func<Guid, BaseItem?>? resolveItem = null)
    {
        if (sources is null || sources.Count == 0)
        {
            return;
        }

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var sourceItem = ResolveSourceItem(item, source, resolveItem);
            if (sourceItem is null
                || !StrmItem.IsStrm(sourceItem)
                || !StrmItem.TryReadRemoteUrl(sourceItem.Path, out var url))
            {
                continue;
            }

            ApplyTarget(source, url);
        }
    }

    /// <summary>
    /// Applies the address the client should play. When “publish the resolved direct URL” is enabled the
    /// <c>.strm</c> URL is resolved server-side (following redirects) and the final address is published,
    /// which removes one redirect hop for direct-play clients that read <c>Path</c> instead of calling
    /// <c>/Videos/{id}/stream</c>. Any failure falls back to the raw <c>.strm</c> URL: a slow or broken
    /// resolver must never delay or block playback.
    /// </summary>
    private async Task ApplyPlaybackTargetAsync(
        BaseItem item,
        IReadOnlyList<MediaSourceInfo> sources,
        CancellationToken cancellationToken)
    {
        if (sources is null || sources.Count == 0)
        {
            return;
        }

        var targets = new List<(MediaSourceInfo Source, string RemoteUrl)>();
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var sourceItem = ResolveSourceItem(item, source, id => _libraryManager.GetItemById(id));
            if (sourceItem is null
                || !StrmItem.IsStrm(sourceItem)
                || !StrmItem.TryReadRemoteUrl(sourceItem.Path, out var remoteUrl))
            {
                continue;
            }

            targets.Add((source, remoteUrl));
        }

        if (targets.Count == 0)
        {
            return;
        }

        var settings = StrmDirectRedirect.FromConfiguration(Plugin.Instance?.Configuration);
        var client = ResolveClientName();

        if (settings.Enabled && settings.Proxy)
        {
            var proxied = false;
            foreach (var target in targets)
            {
                var proxyPath = BuildProxyPath(item, target.Source);
                if (proxyPath is null)
                {
                    continue;
                }

                ApplyTarget(target.Source, proxyPath);
                proxied = true;
            }

            if (proxied)
            {
                if (_publishApplied.Mark(item.Id))
                {
                    _logger.LogInformation(
                        "FastSTRM: Routing {Name} through the proxy (client={Client}); Path now points at this server",
                        LogSafe.Name(item),
                        LogSafe.Sanitize(client, 48));
                }

                return;
            }
        }

        var processedSources = new List<MediaSourceInfo>(targets.Count);

        if (!settings.Enabled || !settings.PublishResolvedUrl)
        {
            foreach (var target in targets)
            {
                ApplyTarget(target.Source, target.RemoteUrl);
                processedSources.Add(target.Source);
            }

            ApplyDirectPlayPolicy(item, processedSources, settings, client);
            return;
        }

        foreach (var target in targets)
        {
            var resolved = await ResolvePublishTargetAsync(item, target.RemoteUrl, settings, cancellationToken)
                .ConfigureAwait(false);

            ApplyTarget(target.Source, resolved ?? target.RemoteUrl);
            processedSources.Add(target.Source);
        }

        ApplyDirectPlayPolicy(item, processedSources, settings, client);
    }

    /// <summary>
    /// Steers direct-play-only clients at the stream endpoint, the way MediaWarp rewrites <c>PlaybackInfo</c>:
    /// a <c>.strm</c> item can only ever be direct-played, and advertising transcoding makes clients pick a
    /// remux/HLS URL that Jellyfin has to serve by pulling the whole remote file. The advertised option list is
    /// cut down to the static direct stream, which the 302 filter can then answer.
    /// </summary>
    /// <remarks>
    /// Mirrors MediaWarp's HTTPStrm handling: <c>SupportsDirectPlay=true</c>, <c>SupportsTranscoding=false</c> and
    /// the transcoding URL fields removed. It is skipped in proxy mode (MediaWarp keeps transcoding there) and
    /// for clients the administrator excluded from the redirect, whose behaviour must not change.
    /// </remarks>
    private void ApplyDirectPlayPolicy(
        BaseItem item,
        IReadOnlyList<MediaSourceInfo> sources,
        StrmDirectRedirect.Settings settings,
        string? client)
    {
        if (!settings.Enabled
            || settings.Proxy
            || LiveTvDirectPlay.IsListed(client, settings.ClientBlacklist))
        {
            return;
        }

        if (ForceDirectPlay(sources) && _directPlayForced.Mark(item.Id))
        {
            _logger.LogInformation(
                "FastSTRM: Disabled transcoding for {Name} so the client is steered to the direct stream (client={Client})",
                LogSafe.Name(item),
                LogSafe.Sanitize(client, 48));
        }
    }

    /// <summary>
    /// Rewrites the advertised options of every source to "direct play only" and reports whether anything
    /// changed. The transcoding fields are cleared as well as the flags: some clients ignore
    /// <c>SupportsTranscoding</c> and follow a leftover <c>TranscodingUrl</c> instead.
    /// </summary>
    internal static bool ForceDirectPlay(IReadOnlyList<MediaSourceInfo> sources)
    {
        var changed = false;

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];

            if (!source.SupportsDirectPlay)
            {
                source.SupportsDirectPlay = true;
                changed = true;
            }

            if (source.SupportsTranscoding)
            {
                source.SupportsTranscoding = false;
                changed = true;
            }

            if (source.TranscodingUrl is not null)
            {
                source.TranscodingUrl = null;
                changed = true;
            }

            if (source.TranscodingContainer is not null)
            {
                source.TranscodingContainer = null;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Builds the local stream URL a direct-play client should use when proxy mode is on.
    /// </summary>
    /// <remarks>
    /// Direct-play clients (Infuse, SenPlayer, Polaris, ...) play <c>Path</c> and never call
    /// <c>/Videos/{id}/stream</c>, so a proxy that only hooks the stream endpoint would never see their
    /// traffic. Pointing <c>Path</c> back at this server puts the proxy in the path. The
    /// <c>faststrm_proxy=1</c> marker tells the filter that this request must be proxied and must never fall
    /// back to the native path — falling back to Jellyfin's own URL would loop.
    /// </remarks>
    private string? BuildProxyPath(BaseItem item, MediaSourceInfo source)
    {
        HttpRequest? request;

        try
        {
            request = GetHttpContextAccessor()?.HttpContext?.Request;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to build the proxy path for {Name}", LogSafe.Name(item));
            return null;
        }

        var host = request?.Host.Value;
        if (request is null || string.IsNullOrEmpty(host))
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.Append(request.Scheme)
            .Append("://")
            .Append(host)
            .Append("/Videos/")
            .Append(item.Id.ToString("N"))
            .Append("/stream?static=true&faststrm_proxy=1&mediaSourceId=");

        var sourceId = source.Id;
        builder.Append(Uri.EscapeDataString(string.IsNullOrEmpty(sourceId) ? item.Id.ToString("N") : sourceId));

        var apiKey = request.Query["api_key"].ToString();
        if (string.IsNullOrEmpty(apiKey))
        {
            apiKey = request.Headers["X-Emby-Token"].ToString();
        }

        if (!string.IsNullOrEmpty(apiKey))
        {
            builder.Append("&api_key=").Append(Uri.EscapeDataString(apiKey));
        }

        return builder.ToString();
    }

    private async Task<string?> ResolvePublishTargetAsync(
        BaseItem item,
        string remoteUrl,
        StrmDirectRedirect.Settings settings,
        CancellationToken cancellationToken)
    {
        var requestHost = GetRequestHost();

        if (!StrmDirectRedirect.TryGetPublishTarget(remoteUrl, requestHost, settings, out var candidate, out var reason))
        {
            LogPublishFallback(item, reason);
            return null;
        }

        RemoteSizeService.FinalUrlResult? resolved;

        try
        {
            resolved = await _remoteSize.ResolveFinalUrlAsync(
                candidate,
                PublishResolveTimeout,
                requireRange: false,
                cancellationToken,
                RemoteSizeService.PublishUrlTtl,
                userAgent: GetRequestUserAgent()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Resolving the direct URL of {Name} failed", LogSafe.Name(item));
            return null;
        }

        if (resolved is not { IsMediaContentType: true } result
            || !StrmDirectRedirect.IsUsableLocation(result.Url, requestHost))
        {
            LogPublishFallback(item, "unresolved");
            return null;
        }

        if (_publishApplied.Mark(item.Id))
        {
            _logger.LogInformation(
                "FastSTRM: Publishing the resolved direct URL for {Name} (host={Host}, strm={StrmHost})",
                LogSafe.Name(item),
                HostOf(result.Url),
                HostOf(remoteUrl));
        }

        return result.Url;
    }

    private static BaseItem? ResolveSourceItem(
        BaseItem item,
        MediaSourceInfo source,
        Func<Guid, BaseItem?>? resolveItem)
    {
        if (string.IsNullOrEmpty(source.Id)
            || !Guid.TryParse(source.Id, out var sourceItemId)
            || sourceItemId == Guid.Empty
            || sourceItemId == item.Id)
        {
            return item;
        }

        return resolveItem?.Invoke(sourceItemId);
    }

    private static void ApplyTarget(MediaSourceInfo source, string url)
    {
        var container = StrmItem.GetRemoteContainer(url);

        if (!string.Equals(source.Path, url, StringComparison.Ordinal))
        {
            source.Path = url;
        }

        source.Protocol = MediaProtocol.Http;
        source.IsRemote = true;

        if (container is not null && !string.Equals(source.Container, container, StringComparison.Ordinal))
        {
            source.Container = container;
        }
    }

    private string? GetRequestHost()
    {
        try
        {
            return GetHttpContextAccessor()?.HttpContext?.Request.Host.Value;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to resolve the request host while publishing a direct URL");
            return null;
        }
    }

    /// <summary>
    /// The requesting client's own <c>User-Agent</c>, used when resolving a URL that will be handed to that
    /// client (cloud-drive gateways answer an unknown agent with a placeholder document).
    /// </summary>
    private string? GetRequestUserAgent()
    {
        try
        {
            return GetHttpContextAccessor()?.HttpContext?.Request.Headers.UserAgent.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to resolve the request user agent");
            return null;
        }
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid)";

    private void LogPublishFallback(BaseItem item, string reason)
    {
        if (_publishFallbackLogged.Mark(item.Id))
        {
            _logger.LogDebug(
                "FastSTRM: Keeping the .strm URL in PlaybackInfo for {Name} ({Reason})",
                LogSafe.Name(item),
                reason);
        }
    }

    private void WarnIfStreamInfoMissing(
        BaseItem item,
        bool hasStreamInfo,
        bool probeUnsupported,
        IReadOnlyList<MediaSourceInfo>? sources,
        int? backgroundProbeDelaySeconds)
    {
        if (hasStreamInfo)
        {
            _warned.Forget(item.Id);
            return;
        }

        if (probeUnsupported)
        {
            if (_warned.Mark(item.Id))
            {
                _logger.LogInformation(
                    "FastSTRM: {Name} is a disc image (.iso) that ffprobe cannot read, so it is never probed and its duration and track information stay unavailable",
                    LogSafe.Name(item));
            }

            return;
        }

        var hasVideoStream = sources is not null
                             && sources.Any(source =>
                                 source.MediaStreams is not null
                                 && source.MediaStreams.Any(stream => stream.Type == MediaStreamType.Video));

        if (hasVideoStream)
        {
            _warned.Forget(item.Id);
            return;
        }

        if (!_warned.Mark(item.Id))
        {
            return;
        }

        if (backgroundProbeDelaySeconds.HasValue)
        {
            _logger.LogWarning(
                "FastSTRM: {Name} has no stream info yet because probing was skipped, so progress stays in memory until a background probe runs in {Delay}s",
                LogSafe.Name(item),
                backgroundProbeDelaySeconds.Value);
            return;
        }

        _logger.LogWarning(
            "FastSTRM: {Name} has no stream info and background probing is disabled, so progress stays in memory and its duration stays unknown",
            LogSafe.Name(item));
    }

    public void AddParts(IEnumerable<IMediaSourceProvider> providers)
        => _inner.AddParts(providers);

    public IReadOnlyList<MediaStream> GetMediaStreams(Guid itemId)
        => _inner.GetMediaStreams(itemId);

    public IReadOnlyList<MediaStream> GetMediaStreams(MediaStreamQuery query)
        => _inner.GetMediaStreams(query);

    public IReadOnlyList<MediaAttachment> GetMediaAttachments(Guid itemId)
        => _inner.GetMediaAttachments(itemId);

    public IReadOnlyList<MediaAttachment> GetMediaAttachments(MediaAttachmentQuery query)
        => _inner.GetMediaAttachments(query);

    public IReadOnlyList<MediaSourceInfo> GetStaticMediaSources(BaseItem item, bool enablePathSubstitution, User? user = null)
    {
        var sources = _inner.GetStaticMediaSources(item, enablePathSubstitution, user);

        ApplyShortcutTarget(item, sources, id => _libraryManager.GetItemById(id));

        if (StrmItem.IsStrm(item))
        {
            _remoteSize.ApplySizeToSources(item, sources);
        }

        return sources;
    }

    public Task<MediaSourceInfo> GetMediaSource(BaseItem item, string mediaSourceId, string liveStreamId, bool enablePathSubstitution, CancellationToken cancellationToken)
        => _inner.GetMediaSource(item, mediaSourceId, liveStreamId, enablePathSubstitution, cancellationToken);

    public Task<LiveStreamResponse> OpenLiveStream(LiveStreamRequest request, CancellationToken cancellationToken)
        => _inner.OpenLiveStream(request, cancellationToken);

    public Task<Tuple<LiveStreamResponse, IDirectStreamProvider>> OpenLiveStreamInternal(LiveStreamRequest request, CancellationToken cancellationToken)
        => _inner.OpenLiveStreamInternal(request, cancellationToken);

    public Task<MediaSourceInfo> GetLiveStream(string id, CancellationToken cancellationToken)
        => _inner.GetLiveStream(id, cancellationToken);

    public Task<Tuple<MediaSourceInfo, IDirectStreamProvider>> GetLiveStreamWithDirectStreamProvider(string id, CancellationToken cancellationToken)
        => _inner.GetLiveStreamWithDirectStreamProvider(id, cancellationToken);

    public ILiveStream GetLiveStreamInfo(string id)
        => _inner.GetLiveStreamInfo(id);

    public ILiveStream GetLiveStreamInfoByUniqueId(string uniqueId)
        => _inner.GetLiveStreamInfoByUniqueId(uniqueId);

    public Task<IReadOnlyList<MediaSourceInfo>> GetRecordingStreamMediaSources(ActiveRecordingInfo info, CancellationToken cancellationToken)
        => _inner.GetRecordingStreamMediaSources(info, cancellationToken);

    public Task CloseLiveStream(string id)
        => _inner.CloseLiveStream(id);

    public Task<MediaSourceInfo> GetLiveStreamMediaInfo(string id, CancellationToken cancellationToken)
        => _inner.GetLiveStreamMediaInfo(id, cancellationToken);

    public bool SupportsDirectStream(string path, MediaProtocol protocol)
        => _inner.SupportsDirectStream(path, protocol);

    public MediaProtocol GetPathProtocol(string path)
        => _inner.GetPathProtocol(path);

    public void SetDefaultAudioAndSubtitleStreamIndices(BaseItem item, MediaSourceInfo source, User user)
        => _inner.SetDefaultAudioAndSubtitleStreamIndices(item, source, user);

    public Task AddMediaInfoWithProbe(MediaSourceInfo mediaSource, bool isAudio, string cacheKey, bool addProbeDelay, bool isLiveStream, CancellationToken cancellationToken)
        => _inner.AddMediaInfoWithProbe(mediaSource, isAudio, cacheKey, addProbeDelay, isLiveStream, cancellationToken);

    public void Dispose()
    {
        if (_disposeInner && _inner is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private readonly record struct PlaybackCall(long UtcTicks, int Call);
}
