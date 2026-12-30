using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

public sealed class RemoteSizeService : IDisposable
{
    public const long MinimumPlausibleMediaSize = 1024L * 1024L;

    public const long MinAcceptableRemoteSize = 4L * 1024L;

    private const int MaxCacheEntries = 8192;

    private const int MaxFinalUrlEntries = 2048;

    private const int MinConcurrentResolutions = 2;

    private const int MaxConcurrentResolutions = 8;

    private const int PlaybackResolutionLimit = 4;

    private const int MaxRedirects = 3;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private static readonly TimeSpan FailureTtl = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan PlaybackSizeLookupTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan ForceReuseWindow = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan FinalUrlTtl = TimeSpan.FromMinutes(5);

    internal static readonly TimeSpan PublishUrlTtl = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan FinalUrlFailureTtl = TimeSpan.FromMinutes(2);

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

        private static readonly HttpClient StreamHttpClient = CreateStreamHttpClient();

    private static readonly string[] ProxyEnvironmentVariables =
    {
        "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy"
    };

    private readonly HttpClient _http;

    private readonly bool _ownsHttpClient;

    private readonly bool? _fixedAllowPrivateTargets;

    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<RemoteSizeService> _logger;

    private readonly ConcurrencyGate _gate = new(ReadResolutionLimit);

    private readonly ConcurrencyGate _playbackGate = new(() => PlaybackResolutionLimit);

    private readonly ConcurrentDictionary<Guid, CachedSize> _itemSizes = new();

    private readonly ConcurrentDictionary<string, CachedSize> _urlSizes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RemoteSizeLookup>> _pendingSizes = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CachedFinalUrl> _finalUrls = new(StringComparer.Ordinal);
    private readonly SharedWork<(string Key, TimeSpan Timeout), FinalUrlResult?> _redirects = new();

    private readonly FailureMemo<string> _finalUrlFailures = new();

    private readonly FailureMemo<Guid> _failedItems = new();

    public RemoteSizeService(ILibraryManager libraryManager, ILogger<RemoteSizeService> logger)
        : this(libraryManager, logger, null)
    {
    }

    internal RemoteSizeService(
        ILibraryManager libraryManager,
        ILogger<RemoteSizeService> logger,
        HttpMessageHandler? handler,
        bool? allowPrivateTargets = null)
    {
        _libraryManager = libraryManager;
        _logger = logger;
        _fixedAllowPrivateTargets = allowPrivateTargets;
        _ownsHttpClient = handler is not null;
        _http = handler is null
            ? SharedHttpClient
            : new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private bool AllowPrivateNetworkTargets
        => _fixedAllowPrivateTargets ?? ReadAllowPrivateNetworkTargets();

    private static bool ReadAllowPrivateNetworkTargets()
        => Plugin.Instance?.Configuration?.AllowPrivateNetworkTargets
           ?? PluginConfiguration.DefaultAllowPrivateNetworkTargets;

    private static int ReadResolutionLimit()
    {
        var configured = Plugin.Instance?.Configuration?.GetMaxConcurrentProbes()
                         ?? PluginConfiguration.MinConcurrentProbes;

        return Math.Clamp(configured, MinConcurrentResolutions, MaxConcurrentResolutions);
    }

    public static bool NeedsRemoteSize(BaseItem item)
        => item.Size is null || item.Size.Value < MinimumPlausibleMediaSize;

    public static bool IsRemoteSizeMissing(BaseItem item)
    {
        if (!NeedsRemoteSize(item))
        {
            return false;
        }

        if (item.Size is not long stored || stored <= 0)
        {
            return true;
        }

        if (stored < MinAcceptableRemoteSize)
        {
            return true;
        }

        if (string.IsNullOrEmpty(item.Path))
        {
            return true;
        }

        if (!StrmItem.TryGetLength(item.Path, out var strmFileLength))
        {
            return true;
        }

        return strmFileLength <= 0 || stored == strmFileLength;
    }

    private static bool IsAlreadyResolved(BaseItem item, long strmFileLength)
        => strmFileLength > 0
           && item.Size is long stored
           && stored > 0
           && stored != strmFileLength
           && stored < MinimumPlausibleMediaSize;

    public long? TryGetCachedSize(Guid itemId)
    {
        if (!_itemSizes.TryGetValue(itemId, out var cached))
        {
            return null;
        }

        if (cached.IsExpired())
        {
            _itemSizes.TryRemove(itemId, out _);
            return null;
        }

        return cached.Size;
    }

    public void Forget(Guid itemId)
    {
        if (itemId == Guid.Empty)
        {
            return;
        }

        _itemSizes.TryRemove(itemId, out _);

        _failedItems.Remove(itemId);
    }

    public void ClearCache()
    {
        _itemSizes.Clear();
        _urlSizes.Clear();
        _failedItems.Clear();

        _finalUrls.Clear();
        _finalUrlFailures.Clear();
    }

    public void ApplySizeToSources(BaseItem item, IReadOnlyList<MediaSourceInfo>? sources)
    {
        if (sources is null || sources.Count == 0)
        {
            return;
        }

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var sourceItem = ResolveSourceItem(item, source);
            if (sourceItem is null || !StrmItem.IsStrm(sourceItem))
            {
                continue;
            }

            var size = ResolveSizeToPublish(sourceItem);
            if (size is null)
            {
                continue;
            }

            if (source.Size != size)
            {
                source.Size = size;
            }
        }
    }

    private BaseItem? ResolveSourceItem(BaseItem item, MediaSourceInfo source)
    {
        if (string.IsNullOrEmpty(source.Id)
            || !Guid.TryParse(source.Id, out var sourceItemId)
            || sourceItemId == Guid.Empty
            || sourceItemId == item.Id)
        {
            return item;
        }

        return _libraryManager.GetItemById(sourceItemId);
    }

    public async Task<long?> EnsureRemoteSizeAsync(BaseItem item, CancellationToken cancellationToken)
    {
        var cached = TryGetCachedSize(item.Id);
        if (cached is not null)
        {
            return cached;
        }

        if (!StrmItem.IsStrm(item) || !NeedsRemoteSize(item))
        {
            return item.Size;
        }

        if (IsRecentlyFailed(item.Id))
        {
            return null;
        }

        if (!StrmItem.TryReadRemoteUrl(item.Path, out var url))
        {
            return null;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PlaybackSizeLookupTimeout);

        try
        {
            var lookup = await LookupSharedAsync(url, _playbackGate, false, timeoutCts.Token).ConfigureAwait(false);

            if (lookup.Size is not long size)
            {
                RememberFailure(item.Id);
                _logger.LogDebug(
                    "FastSTRM: Could not resolve the remote size of {Name} before playback; keeping the stored size",
                    LogSafe.Name(item));
                return null;
            }

            Remember(item.Id, size);

            PersistInBackground(item, size, force: false);
            return size;
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                RememberFailure(item.Id);
            }

            _logger.LogDebug(
                "FastSTRM: The playback-time size lookup for {Name} was cancelled after {Timeout}ms",
                LogSafe.Name(item),
                (int)PlaybackSizeLookupTimeout.TotalMilliseconds);
            return null;
        }
        catch (Exception ex)
        {
            RememberFailure(item.Id);
            _logger.LogDebug(ex, "FastSTRM: The playback-time size lookup for {Name} failed", LogSafe.Name(item));
            return null;
        }
    }

    private bool IsRecentlyFailed(Guid itemId)
        => itemId != Guid.Empty && _failedItems.IsRecent(itemId, FailureTtl);

    private void RememberFailure(Guid itemId)
    {
        if (itemId != Guid.Empty)
        {
            _failedItems.Remember(itemId, MaxCacheEntries);
        }
    }

    private long? ResolveSizeToPublish(BaseItem item)
    {
        var cached = TryGetCachedSize(item.Id);
        if (cached is not null)
        {
            return cached;
        }

        return IsRemoteSizeMissing(item) ? null : item.Size;
    }

    public async Task<long?> ResolveAsync(
        BaseItem item,
        RemoteSizeTrigger trigger,
        CancellationToken cancellationToken)
    {
        var (resolved, shouldPersist) = await ResolveCoreAsync(item, trigger, cancellationToken)
            .ConfigureAwait(false);
        if (shouldPersist && resolved is long size)
        {
            var force = RemoteSizeTriggerPolicy.RequiresRefresh(trigger);
            await PersistAsync(item, size, cancellationToken, force).ConfigureAwait(false);
        }

        return resolved;
    }

    internal async Task<long?> ResolveSizeWithoutPersistAsync(
        BaseItem item,
        RemoteSizeTrigger trigger,
        CancellationToken cancellationToken)
    {
        var (resolved, _) = await ResolveCoreAsync(item, trigger, cancellationToken)
            .ConfigureAwait(false);
        return resolved;
    }

    internal Task PersistResolvedSizeAsync(
        BaseItem item,
        long size,
        CancellationToken cancellationToken,
        bool force)
        => PersistAsync(item, size, cancellationToken, force);

    private async Task<(long? Size, bool ShouldPersist)> ResolveCoreAsync(
        BaseItem item,
        RemoteSizeTrigger trigger,
        CancellationToken cancellationToken)
    {
        if (!RemoteSizeTriggerPolicy.AllowsSizeFill(trigger))
        {
            _logger.LogDebug(
                "FastSTRM: Not resolving the remote size of {Name}; {Trigger} is not a probe trigger",
                LogSafe.Name(item),
                RemoteSizeTriggerPolicy.Describe(trigger));
            return (null, false);
        }

        if (!StrmItem.IsStrm(item))
        {
            return (null, false);
        }

        var force = RemoteSizeTriggerPolicy.RequiresRefresh(trigger);

        if (!force && !NeedsRemoteSize(item))
        {
            return (null, false);
        }

        if (!StrmItem.TryReadRemoteUrl(item.Path, out var url, out var strmFileLength))
        {
            _logger.LogWarning(
                "FastSTRM: No usable http(s) URL in the first non-comment line of {Name}, so its remote size stays unchanged",
                LogSafe.Name(item));
            return (null, false);
        }

        if (!force && IsAlreadyResolved(item, strmFileLength))
        {
            return (item.Size, false);
        }

        var result = await LookupSharedAsync(url, _gate, force, cancellationToken).ConfigureAwait(false);

        if (result.Size is not long resolved)
        {
            var transport = DescribeTransport();

            _logger.LogDebug(
                "FastSTRM: Remote size lookup for {Name} from {Url} failed with {Reason} (requests go {Transport})",
                LogSafe.Name(item),
                UrlForLog(url),
                result.Detail,
                transport);

            _logger.LogWarning(
                "FastSTRM: Could not resolve the remote size of {Name} ({Reason}) with requests going {Transport}, keeping the stored size",
                LogSafe.Name(item),
                result.Categories,
                transport);
            return (null, false);
        }

        Remember(item.Id, resolved);
        return (resolved, true);
    }

    internal async Task<long?> QueryRemoteSizeAsync(string url, CancellationToken cancellationToken)
        => (await LookupAsync(url, cancellationToken).ConfigureAwait(false)).Size;

    internal async Task<(long? Size, string Diagnostic)> QueryRemoteSizeWithDiagnosticsAsync(
        string url,
        CancellationToken cancellationToken)
    {
        var result = await LookupAsync(url, cancellationToken).ConfigureAwait(false);
        return (result.Size, result.Detail);
    }

    internal Task<FinalUrlResult?> ResolvePublishUrlAsync(
        string url, Guid userId, string? deviceId, TimeSpan timeout,
        CancellationToken cancellationToken, string? userAgent)
        => ResolveFinalUrlAsync(
            url, timeout, false, cancellationToken, PublishUrlTtl, userAgent,
            cacheScope: userId == Guid.Empty || string.IsNullOrWhiteSpace(deviceId) ? null : $"{userId:N}:{deviceId}");

    public async Task<FinalUrlResult?> ResolveFinalUrlAsync(
        string url,
        TimeSpan timeout,
        bool requireRange,
        CancellationToken cancellationToken,
        TimeSpan? cacheTtl = null,
        string? userAgent = null,
        string? cacheScope = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var start) || !IsHttpScheme(start))
        {
            return null;
        }

        var ttl = cacheTtl ?? FinalUrlTtl;
        var cacheable = !string.IsNullOrEmpty(cacheScope);
        var cacheKey = BuildFinalUrlKey(url, requireRange, cacheTtl, userAgent, cacheScope);

        if (cacheable
            && _finalUrls.TryGetValue(cacheKey, out var cached)
            && !cached.IsExpired())
        {
            if (await IsTargetAllowedAsync(new Uri(cached.Result.Url, UriKind.Absolute), cancellationToken)
                    .ConfigureAwait(false))
            {
                return cached.Result;
            }

            _finalUrls.TryRemove(cacheKey, out _);
        }

        if (cacheable && IsFinalUrlRecentlyFailed(cacheKey))
        {
            return null;
        }

        var effectiveTimeout = timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(3) : timeout;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(effectiveTimeout);

        try
        {
            if (!await IsTargetAllowedAsync(start, timeoutCts.Token).ConfigureAwait(false))
            {
                return null;
            }

            var result = cacheable
                ? await _redirects.RunAsync((cacheKey, timeout),
                    async sharedCt =>
                    {
                        using var sharedTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(sharedCt);
                        sharedTimeoutCts.CancelAfter(effectiveTimeout);
                        return await ProbeFinalUrlAsync(start, requireRange, userAgent, sharedTimeoutCts.Token).ConfigureAwait(false);
                    }, timeoutCts.Token).ConfigureAwait(false)
                : await ProbeFinalUrlAsync(start, requireRange, userAgent, timeoutCts.Token).ConfigureAwait(false);
            if (result is null)
            {
                RememberFailure();
                return null;
            }

            if (cacheable)
            {
                _finalUrlFailures.Remove(cacheKey);
                RememberFinalUrl(cacheKey, result.Value, ttl);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            RememberFailure();
            _logger.LogDebug(
                "FastSTRM: The final URL lookup for {Url} timed out after {Timeout}ms",
                UrlForLog(url),
                (int)timeout.TotalMilliseconds);
            return null;
        }
        catch (Exception ex)
        {
            RememberFailure();
            _logger.LogDebug(ex, "FastSTRM: The final URL lookup for {Url} failed", UrlForLog(url));
            return null;
        }

        void RememberFailure()
        {
            if (cacheable && !cancellationToken.IsCancellationRequested)
            {
                RememberFinalUrlFailure(cacheKey);
            }
        }
    }

        internal async Task<bool> CanReachAsync(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsHttpScheme(uri))
        {
            return false;
        }

        return await IsTargetAllowedAsync(uri, cancellationToken).ConfigureAwait(false);
    }

        internal static Task<HttpResponseMessage> SendStreamingAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => StreamHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    private async Task<FinalUrlResult?> ProbeFinalUrlAsync(
        Uri start,
        bool requireRange,
        string? userAgent,
        CancellationToken cancellationToken)
    {
        var notes = new LookupNotes();



        var (headResponse, headUri, headStopped) = await SendFollowingRedirectsAsync(
            CreateHeadRequest,
            start,
            userAgent,
            notes,
            cancellationToken).ConfigureAwait(false);

        if (headStopped)
        {
            return null;
        }

        var acceptsRanges = false;
        var isMedia = true;

        using (headResponse)
        {
            if (headResponse is not null)
            {
                acceptsRanges = HasByteRanges(headResponse);
                isMedia = IsMediaContent(headResponse);

                if (!headResponse.IsSuccessStatusCode)
                {
                    if (headResponse.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
                    {
                        return null;
                    }
                }
                else if (!requireRange || acceptsRanges)
                {
                    return new FinalUrlResult(headUri.OriginalString, acceptsRanges, isMedia);
                }
            }
        }

        var (getResponse, getUri, getStopped) = await SendFollowingRedirectsAsync(
            CreateRangedGetRequest,
            headUri,
            userAgent,
            notes,
            cancellationToken).ConfigureAwait(false);

        using (getResponse)
        {
            if (getStopped || getResponse is null)
            {
                return null;
            }

            if (!getResponse.IsSuccessStatusCode
                || getResponse.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
            {
                return null;
            }

            acceptsRanges = HasByteRanges(getResponse);
            isMedia = IsMediaContent(getResponse);
            await DrainTinyBodyAsync(getResponse, cancellationToken).ConfigureAwait(false);

            return new FinalUrlResult(getUri.OriginalString, acceptsRanges, isMedia);
        }
    }

    private static bool HasByteRanges(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            return true;
        }

        return response.Headers.TryGetValues("Accept-Ranges", out var values)
               && values.Any(value => value.Contains("bytes", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsMediaContent(HttpResponseMessage response)
        => !IsHtmlResponse(response) && !IsNonMediaContentType(response);

    private bool IsFinalUrlRecentlyFailed(string cacheKey)
        => _finalUrlFailures.IsRecent(cacheKey, FinalUrlFailureTtl);

    private string BuildFinalUrlKey(
        string url,
        bool requireRange,
        TimeSpan? publishTtl,
        string? userAgent,
        string? cacheScope)
    {
        var policy = AllowPrivateNetworkTargets ? "private" : "public";
        return string.Join(
            "\u0001",
            url,
            requireRange ? "range" : "any",
            publishTtl.HasValue ? "publish" : "lookup",
            policy,
            cacheScope ?? string.Empty,
            userAgent ?? string.Empty);
    }

    private void RememberFinalUrlFailure(string cacheKey)
        => _finalUrlFailures.Remember(cacheKey, MaxFinalUrlEntries);

    private void RememberFinalUrl(string cacheKey, FinalUrlResult result, TimeSpan ttl)
    {
        PruneFinalUrlsIfNeeded();
        _finalUrls[cacheKey] = new CachedFinalUrl(result, DateTime.UtcNow.Ticks, ttl.Ticks);
    }

    private void PruneFinalUrlsIfNeeded()
        => PruneCache(_finalUrls, MaxFinalUrlEntries, FinalUrlTtl, static value => value.UtcTicks);

    private async Task<RemoteSizeLookup> LookupAsync(string url, CancellationToken cancellationToken)
    {
        var notes = new LookupNotes();

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return new RemoteSizeLookup(null, "the url is not an absolute uri", "invalid-url");
        }

        if (!IsHttpScheme(uri))
        {
            return new RemoteSizeLookup(null, "the url is not an http(s) url", "invalid-url");
        }

        if (!await IsTargetAllowedAsync(uri, cancellationToken).ConfigureAwait(false))
        {
            notes.Add("blocked-target", "the target address is not allowed by the allowed-target setting");
            return new RemoteSizeLookup(null, notes.Summarize(), notes.SummarizeCategories());
        }

        var (fromHead, finalUri, stopped) = await TryHeadAsync(uri, notes, cancellationToken).ConfigureAwait(false);
        if (fromHead is not null)
        {
            return new RemoteSizeLookup(fromHead, "ok (HEAD)", "ok");
        }

        if (stopped)
        {
            return new RemoteSizeLookup(null, notes.Summarize(), notes.SummarizeCategories());
        }

        var fromGet = await TryRangedGetAsync(finalUri, notes, cancellationToken).ConfigureAwait(false);
        return fromGet is not null
            ? new RemoteSizeLookup(fromGet, "ok (ranged GET)", "ok")
            : new RemoteSizeLookup(null, notes.Summarize(), notes.SummarizeCategories());
    }

    private async Task<bool> IsTargetAllowedAsync(Uri uri, CancellationToken cancellationToken)
    {
        var allowPrivate = AllowPrivateNetworkTargets;
        if (await StreamHttpTransport
                .IsTargetAllowedAsync(uri, allowPrivate, cancellationToken)
                .ConfigureAwait(false))
        {
            return true;
        }

        _logger.LogWarning(
            "FastSTRM: Refusing to query {Url} because its address is not an allowed stream target (see 'Allow requests to private network addresses')",
            UrlForLog(uri.ToString()));
        return false;
    }

    private async Task<(HttpResponseMessage? Response, Uri FinalUri, bool Stopped)> SendFollowingRedirectsAsync(
        Func<Uri, HttpRequestMessage> createRequest,
        Uri startUri,
        string? userAgent,
        LookupNotes notes,
        CancellationToken cancellationToken)
    {
        var current = startUri;

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (hop > 0 && !await IsTargetAllowedAsync(current, cancellationToken).ConfigureAwait(false))
            {
                notes.Add("redirect", $"redirect #{hop} pointed at a target that is not allowed by the allowed-target setting");
                return (null, current, true);
            }

            using var request = createRequest(current);
            ApplyUserAgent(request, userAgent);
            var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!IsRedirect(response.StatusCode))
            {
                return (response, current, false);
            }

            var location = response.Headers.Location;
            var status = (int)response.StatusCode;
            response.Dispose();

            if (location is null)
            {
                notes.Add("redirect", $"HTTP {status} redirect without a Location header");
                return (null, current, true);
            }

            current = location.IsAbsoluteUri ? location : new Uri(current, location);

            if (!IsHttpScheme(current))
            {
                notes.Add("redirect", $"redirect #{hop + 1} pointed at a non-http(s) scheme");
                return (null, current, true);
            }
        }

        notes.Add("redirect", $"more than {MaxRedirects} redirects");
        return (null, current, true);
    }

    private static bool IsRedirect(HttpStatusCode status)
        => status is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Redirect
            or HttpStatusCode.RedirectMethod
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsHttpScheme(Uri uri)
        => string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
           || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static HttpRequestMessage CreateHeadRequest(Uri target)
        => new(HttpMethod.Head, target);

    private static HttpRequestMessage CreateRangedGetRequest(Uri target)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Range = new RangeHeaderValue(0, 1);
        return request;
    }

        private static void ApplyUserAgent(HttpRequestMessage request, string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return;
        }

        request.Headers.Remove("User-Agent");
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
    }

    private async Task<(long? Size, Uri FinalUri, bool Stopped)> TryHeadAsync(
        Uri uri,
        LookupNotes notes,
        CancellationToken cancellationToken)
    {
        var finalUri = uri;

        try
        {
            using var timeoutCts = BeginRequestTimeout(cancellationToken);
            var token = timeoutCts.Token;

            var (response, nextUri, stopped) = await SendFollowingRedirectsAsync(
                CreateHeadRequest,
                uri,
                userAgent: null,
                notes,
                token).ConfigureAwait(false);

            finalUri = nextUri;

            using (response)
            {
                if (stopped || response is null)
                {
                    return (null, finalUri, stopped);
                }

                if (!response.IsSuccessStatusCode)
                {
                    notes.Add("http-error", $"HEAD returned {DescribeStatus(response)}");
                    return (null, finalUri, false);
                }

                if (IsHtmlResponse(response))
                {
                    notes.Add(
                        "not-a-media-file",
                        $"HEAD returned {DescribeStatus(response)} as {DescribeContentType(response)}, which is not a media file");
                    return (null, finalUri, false);
                }

                var contentLength = response.Content.Headers.ContentLength;
                if (IsAcceptableRemoteSize(contentLength))
                {
                    return (contentLength, finalUri, false);
                }

                notes.Add(
                    "no-length",
                    $"HEAD returned {DescribeStatus(response)} without a usable Content-Length ({DescribeLength(contentLength)})");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            notes.Add("timeout", $"HEAD timed out after {GetTimeoutSeconds()}s");
            _logger.LogDebug("FastSTRM: The HEAD request for {Url} timed out, trying a ranged GET", UrlForLog(uri.ToString()));
        }
        catch (HttpRequestException ex)
        {
            notes.Add("request-failed", "HEAD failed: " + Short(ex.Message));
            _logger.LogDebug(ex, "FastSTRM: The HEAD request for {Url} failed", UrlForLog(uri.ToString()));
        }

        return (null, finalUri, false);
    }

    private async Task<long?> TryRangedGetAsync(
        Uri uri,
        LookupNotes notes,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = BeginRequestTimeout(cancellationToken);
            var token = timeoutCts.Token;

            var (response, _, _) = await SendFollowingRedirectsAsync(
                CreateRangedGetRequest,
                uri,
                userAgent: null,
                notes,
                token).ConfigureAwait(false);

            using (response)
            {
                if (response is null)
                {
                    return null;
                }

                if (IsHtmlResponse(response))
                {
                    notes.Add(
                        "not-a-media-file",
                        $"{DescribeStatus(response)} answered as {DescribeContentType(response)}, which is not a media file");
                    return null;
                }

                var totalLength = response.Content.Headers.ContentRange?.Length;
                if (IsAcceptableRemoteSize(totalLength))
                {
                    await DrainTinyBodyAsync(response, token).ConfigureAwait(false);
                    return totalLength;
                }

                var contentLength = response.Content.Headers.ContentLength;
                if (response.StatusCode == HttpStatusCode.OK
                    && IsAcceptableRemoteSize(contentLength)
                    && !IsNonMediaContentType(response))
                {
                    return contentLength;
                }

                notes.Add(
                    "no-length",
                    $"{DescribeStatus(response)} without a usable Content-Range ({DescribeLength(totalLength)}), "
                    + $"Content-Length {DescribeLength(contentLength)}");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            notes.Add("timeout", $"ranged GET timed out after {GetTimeoutSeconds()}s");
            _logger.LogDebug("FastSTRM: The size request for {Url} timed out", UrlForLog(uri.ToString()));
        }
        catch (HttpRequestException ex)
        {
            notes.Add("request-failed", "ranged GET failed: " + Short(ex.Message));
            _logger.LogDebug(ex, "FastSTRM: The size request for {Url} failed", UrlForLog(uri.ToString()));
        }

        return null;
    }

    private static string DescribeStatus(HttpResponseMessage response)
        => $"HTTP {(int)response.StatusCode} {Short(response.ReasonPhrase ?? string.Empty, 40)}".TrimEnd();

    private static string DescribeLength(long? length)
        => length is long value ? value.ToString(CultureInfo.InvariantCulture) : "none";

    private static bool IsHtmlResponse(HttpResponseMessage response)
        => response.Content.Headers.ContentType?.MediaType is string mediaType
           && mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonMediaContentType(HttpResponseMessage response)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null)
        {
            return false;
        }

        return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static string DescribeContentType(HttpResponseMessage response)
        => Short(response.Content.Headers.ContentType?.MediaType ?? "an unknown content type", 40);

    private static string Short(string? value, int maxLength = 160)
        => LogSafe.Sanitize(value, maxLength).Trim();

    public static string DescribeTransport()
    {
        foreach (var name in ProxyEnvironmentVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return "through proxy " + RedactProxy(value);
            }
        }

        return "directly (no proxy configured)";
    }

    internal static bool HasProxyConfigured()
        => ProxyEnvironmentVariables.Any(name => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)));

    private static string RedactProxy(string value)
    {
        var trimmed = value.Trim();

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            return $"{uri.Scheme}://{authority}";
        }

        return trimmed.Contains('@', StringComparison.Ordinal)
            ? Short(trimmed[(trimmed.LastIndexOf('@') + 1)..], 80)
            : Short(trimmed, 80);
    }

    private sealed class LookupNotes
    {
        private const int MaxNotes = 4;

        private readonly List<string> _notes = new();

        private readonly HashSet<string> _categories = new(StringComparer.Ordinal);

        public void Add(string category, string detail)
        {
            _categories.Add(category);

            if (_notes.Count < MaxNotes && !_notes.Contains(detail, StringComparer.Ordinal))
            {
                _notes.Add(detail);
            }
        }

        public string Summarize()
            => _notes.Count == 0 ? "the endpoint returned no usable answer" : string.Join("; ", _notes);

        public string SummarizeCategories()
            => _categories.Count == 0 ? "no usable answer" : string.Join(", ", _categories);
    }

    private static CancellationTokenSource BeginRequestTimeout(CancellationToken cancellationToken)
    {
        var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(GetTimeoutSeconds()));
        return timeoutCts;
    }

    private static async Task DrainTinyBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        const long MaxDrainedBytes = 64L * 1024L;

        var length = response.Content.Headers.ContentLength;
        if (length is null || length > MaxDrainedBytes)
        {
            return;
        }

        try
        {
            await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static bool IsAcceptableRemoteSize(long? size)
        => size.HasValue && size.Value >= MinAcceptableRemoteSize;

    private static int GetTimeoutSeconds()
        => Plugin.Instance?.Configuration?.GetRemoteSizeTimeoutSeconds()
           ?? PluginConfiguration.DefaultRemoteSizeTimeoutSeconds;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(StreamHttpTransport.CreateHandler(false, 1))
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FastSTRM/3.4 (+jellyfin)");
        return client;
    }

    private static HttpClient CreateStreamHttpClient()
    {
        return new HttpClient(StreamHttpTransport.CreateHandler(true, 5))
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private async Task PersistAsync(BaseItem item, long size, CancellationToken cancellationToken, bool force)
    {
        if (_libraryManager is null || item.Id == Guid.Empty)
        {
            return;
        }

        var current = _libraryManager.GetItemById(item.Id);
        if (current is null)
        {
            return;
        }

        if (!TryStageSize(current, size, force, out var previousSize))
        {
            return;
        }

        try
        {
            await WriteSizeAsync(current, size, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            current.Size = previousSize;
        }
        catch (Exception ex)
        {
            current.Size = previousSize;
            _logger.LogWarning(ex, "FastSTRM: Unable to persist the remote size of {Name}", LogSafe.Name(current));
        }
    }

    private void PersistInBackground(BaseItem item, long size, bool force)
    {
        if (_libraryManager is null || item.Id == Guid.Empty)
        {
            return;
        }

        var itemId = item.Id;
        _ = Task.Run(async () =>
        {
            var current = _libraryManager.GetItemById(itemId);
            if (current is null || !TryStageSize(current, size, force, out var previousSize))
            {
                return;
            }

            try
            {
                await WriteSizeAsync(current, size, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (current.Size == size)
                {
                    current.Size = previousSize;
                }

                _logger.LogDebug(
                    ex,
                    "FastSTRM: Unable to persist the remote size of {Name} in the background",
                    LogSafe.Name(current));
            }
        });
    }

    private bool TryStageSize(BaseItem item, long size, bool force, out long? previousSize)
    {
        previousSize = item.Size;

        if (!ShouldPersist(item, size, force))
        {
            return false;
        }

        item.Size = size;
        return true;
    }

    private bool ShouldPersist(BaseItem item, long size, bool force)
    {
        if (item.Size == size)
        {
            return false;
        }

        return force || NeedsRemoteSize(item);
    }

    private async Task WriteSizeAsync(BaseItem item, long size, CancellationToken cancellationToken)
    {
        await _libraryManager
            .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataImport, cancellationToken)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "FastSTRM: Wrote the remote size of {Name} ({Size} bytes) in place of the .strm file size",
            LogSafe.Name(item),
            size);
    }

    // A query can select a different representation on the same path. Resource
    // identity therefore keeps the query; only the log projection drops it.
    private static string SizeCacheKey(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Query)
            : url;

    private void Remember(Guid itemId, long size)
    {
        PruneIfNeeded(_itemSizes);
        _itemSizes[itemId] = new CachedSize(size, DateTime.UtcNow.Ticks);
    }

    private async Task<RemoteSizeLookup> LookupSharedAsync(
        string url, ConcurrencyGate gate, bool force, CancellationToken token)
    {
        var key = SizeCacheKey(url);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (TryReadSize(key, force, out var cached))
            {
                return cached;
            }

            if (_pendingSizes.TryGetValue(key, out var pending))
            {
                try
                {
                    return await pending.Task.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    // The owner stopped. Retry with this caller's own budget and gate.
                    continue;
                }
            }

            // Publish only active requests, never a queued background probe.
            using var slot = await gate.AcquireAsync(token).ConfigureAwait(false);
            if (TryReadSize(key, force, out cached))
            {
                return cached;
            }

            var owner = new TaskCompletionSource<RemoteSizeLookup>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_pendingSizes.TryAdd(key, owner))
            {
                continue;
            }

            try
            {
                // Only share a cache hit if it also satisfies a full refresh.
                if (TryReadSize(key, true, out cached))
                {
                    owner.SetResult(cached);
                    return cached;
                }

                var result = await LookupAsync(url, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (result.Size is long size)
                {
                    PruneIfNeeded(_urlSizes);
                    _urlSizes[key] = new CachedSize(size, DateTime.UtcNow.Ticks);
                }

                owner.SetResult(result);
                return result;
            }
            finally
            {
                _pendingSizes.TryRemove(key, out _);
                owner.TrySetCanceled();
            }
        }
    }

    private bool TryReadSize(string key, bool force, out RemoteSizeLookup result)
    {
        if (_urlSizes.TryGetValue(key, out var entry) && !entry.IsExpired()
            && (!force || !entry.IsOlderThan(ForceReuseWindow)))
        {
            result = new RemoteSizeLookup(entry.Size, "cache", "ok");
            return true;
        }

        result = default;
        return false;
    }

    private static void PruneIfNeeded<TKey>(ConcurrentDictionary<TKey, CachedSize> cache)
        where TKey : notnull
        => PruneCache(cache, MaxCacheEntries, CacheTtl, static value => value.UtcTicks);

    private static void PruneCache<TKey, TValue>(
        ConcurrentDictionary<TKey, TValue> cache,
        int capacity,
        TimeSpan ttl,
        Func<TValue, long> timestampOf)
        where TKey : notnull
    {
        if (cache.Count < capacity)
        {
            return;
        }

        var cutoff = DateTime.UtcNow.Ticks - ttl.Ticks;
        foreach (var pair in cache)
        {
            if (timestampOf(pair.Value) < cutoff)
            {
                cache.TryRemove(pair.Key, out _);
            }
        }

        var overflow = cache.Count - (capacity * 7 / 8);
        if (overflow <= 0)
        {
            return;
        }

        var victims = cache
            .OrderBy(pair => timestampOf(pair.Value))
            .Take(overflow)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var victim in victims)
        {
            cache.TryRemove(victim, out _);
        }
    }

    private static string UrlForLog(string url) => AuthorityAndPath(url, "(invalid url)");

    private static string AuthorityAndPath(string url, string fallback)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}"
            : fallback;

    private sealed class FailureMemo<TKey>
        where TKey : notnull
    {
        private readonly ConcurrentDictionary<TKey, long> _entries = new();

        private int _count;

        public bool IsRecent(TKey key, TimeSpan ttl)
        {
            if (!_entries.TryGetValue(key, out var failedAtTicks))
            {
                return false;
            }

            if (DateTime.UtcNow.Ticks - failedAtTicks < ttl.Ticks)
            {
                return true;
            }

            if (_entries.TryRemove(key, out _) && Interlocked.Decrement(ref _count) < 0)
            {
                Interlocked.Exchange(ref _count, 0);
            }

            return false;
        }

        public bool Remove(TKey key)
        {
            if (!_entries.TryRemove(key, out _))
            {
                return false;
            }

            if (Interlocked.Decrement(ref _count) < 0)
            {
                Interlocked.Exchange(ref _count, 0);
            }

            return true;
        }

        public void Clear()
        {
            _entries.Clear();
            Interlocked.Exchange(ref _count, 0);
        }

        public void Remember(TKey key, int capacity)
        {
            if (Volatile.Read(ref _count) >= capacity)
            {
                _entries.Clear();
                Interlocked.Exchange(ref _count, 0);
            }

            if (_entries.TryAdd(key, DateTime.UtcNow.Ticks))
            {
                Interlocked.Increment(ref _count);
            }
            else
            {
                _entries[key] = DateTime.UtcNow.Ticks;
            }
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    public readonly record struct FinalUrlResult(string Url, bool AcceptsRanges, bool IsMediaContentType);

    private readonly record struct RemoteSizeLookup(long? Size, string Detail, string Categories);

    private readonly record struct CachedFinalUrl(FinalUrlResult Result, long UtcTicks, long TtlTicks)
    {
        public bool IsExpired() => DateTime.UtcNow.Ticks - UtcTicks > TtlTicks;
    }

    private readonly record struct CachedSize(long Size, long UtcTicks)
    {
        public bool IsExpired() => DateTime.UtcNow.Ticks - UtcTicks > CacheTtl.Ticks;

        public bool IsOlderThan(TimeSpan age) => DateTime.UtcNow.Ticks - UtcTicks > age.Ticks;
    }
}
