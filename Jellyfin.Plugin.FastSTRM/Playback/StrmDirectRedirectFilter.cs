using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

internal sealed class StrmDirectRedirectFilter : IAsyncActionFilter
{
    private const int LogCapacity = 2048;

    private const int ProxyAttempts = 2;

    /// <summary>
    /// HEAD requests are left to Jellyfin's native path, exactly like MediaWarp: a player that probes the
    /// stream with <c>HEAD</c> expects a normal 200 with real headers, and a 302 there makes some clients give
    /// up before they ever send the GET that the redirect is meant for.
    /// </summary>
    internal const string HeadPassthrough = "head-passthrough";

    internal const string ResolveFailed = "resolve-failed";

    /// <summary>
    /// How long the proxy waits for the first body byte of an upstream response before retrying. Upstreams
    /// sometimes accept a range request, send the headers, and then never produce a body; without this the
    /// proxy would block for as long as the client tolerates it (observed: 24 s, zero bytes).
    /// </summary>
    private static readonly TimeSpan ProxyFirstByteTimeout = TimeSpan.FromSeconds(8);

    private readonly ILibraryManager _libraryManager;
    private readonly RemoteSizeService _remoteSize;
    private readonly ILogger<StrmDirectRedirectFilter> _logger;

    private readonly MarkerSet<string> _redirectLogged = new(LogCapacity);

    private readonly MarkerSet<string> _skipLogged = new(LogCapacity);

    public StrmDirectRedirectFilter(
        ILibraryManager libraryManager,
        RemoteSizeService remoteSize,
        ILogger<StrmDirectRedirectFilter> logger)
    {
        _libraryManager = libraryManager;
        _remoteSize = remoteSize;
        _logger = logger;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        Decision decision;

        try
        {
            decision = await DecideAsync(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "FastSTRM: STRM direct redirect failed while deciding; falling back to the native stream path");
            await next().ConfigureAwait(false);
            return;
        }

        if (decision.Location is null)
        {
            if (IsForcedProxy(context.HttpContext.Request))
            {
                _logger.LogWarning(
                    "FastSTRM: Proxy request could not be served ({Reason}); refusing to fall back to the native stream path to avoid a loop",
                    decision.Reason);
                context.Result = new StatusCodeResult(StatusCodes.Status502BadGateway);
                return;
            }

            LogSkip(decision);
            await next().ConfigureAwait(false);
            return;
        }

        if (decision.Settings.Proxy || decision.FallbackToProxy)
        {
            IActionResult? proxied = null;

            try
            {
                proxied = await TryProxyAsync(context, decision).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (context.HttpContext.RequestAborted.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "FastSTRM: Proxy mode failed; falling back to the native stream path");
            }

            if (proxied is not null)
            {
                context.Result = proxied;
                return;
            }

            if (decision.Settings.Proxy)
            {
                await next().ConfigureAwait(false);
                return;
            }

            // The final address could not be resolved, so the redirect would have pointed the player at the
            // unresolved .strm hop. The server relay is the last resort; the client never sees a dead 302.
            _logger.LogWarning(
                "FastSTRM: Could not resolve the final URL of {Name} ({Reason}) and the fallback proxy could not serve it; falling back to the native stream path",
                decision.Item is null ? "(unknown)" : LogSafe.Name(decision.Item),
                decision.Reason);

            await next().ConfigureAwait(false);
            return;
        }

        context.HttpContext.Response.Headers["Cache-Control"] = "no-store";
        context.Result = new RedirectResult(decision.Location, permanent: false);

        if (decision.Item is not null && _redirectLogged.Mark($"{decision.ItemId:N}|{decision.Client}"))
        {
            _logger.LogInformation(
                "FastSTRM: Redirected .strm playback of {Name} to the remote URL (client={Client}, follow302={Follow}, requireRange={RequireRange})",
                LogSafe.Name(decision.Item),
                LogSafe.Sanitize(decision.Client, 48),
                decision.Settings.Follow302,
                decision.Settings.RequireRange);
        }
    }

    private async Task<Decision> DecideAsync(ActionExecutingContext context)
    {
        if (!TryMatch(context, out var isAudio, out var itemId))
        {
            return Decision.Skipped(itemId, "not-stream-route");
        }

        var settings = StrmDirectRedirect.FromConfiguration(Plugin.Instance?.Configuration);
        var request = context.HttpContext.Request;
        var forced = IsForcedProxy(request);

        if (!settings.Enabled)
        {
            return Decision.Skipped(itemId, StrmDirectRedirect.SkipDisabled);
        }

        // HEAD is not redirected: header probes belong to Jellyfin's native path, exactly like MediaWarp.
        // A forced proxy request (built by us) is the one exception and still gets proxied for HEAD.
        var skipReason = GetMethodSkipReason(request.Method, forced);
        if (skipReason is not null)
        {
            return Decision.Skipped(itemId, skipReason);
        }

        var isStatic = IsTrue(GetQuery(request, "static"));
        var hasLiveStreamId = !string.IsNullOrEmpty(GetQuery(request, "liveStreamId"));
        var client = LiveTvDirectPlay.DescribeClient(
            request.Headers["X-Emby-Client"].ToString(),
            request.Headers.UserAgent.ToString());

        var baseItem = _libraryManager.GetItemById(itemId);
        var mediaSourceId = GetMediaSourceId(context, request);
        var item = baseItem is null
            ? null
            : StrmDirectRedirect.ResolvePlaybackItem(
                baseItem,
                mediaSourceId,
                id => baseItem is Video video ? video.GetAlternateVersion(id) : null);

        // A request that we routed to ourselves must never be skipped by the client blacklist: falling back
        // to the native path would make Jellyfin fetch its own URL in a loop.
        if (!StrmDirectRedirect.TryBuild(
                item,
                forced ? null : client,
                isAudio,
                isStatic,
                hasLiveStreamId,
                request.Host.Value,
                settings,
                out var location,
                out var reason))
        {
            return Decision.Skipped(itemId, reason, item, client, settings);
        }

        // Proxy mode forwards the client request verbatim and lets the proxy client follow redirects; a
        // server-side pre-resolution would use the server's own headers and can be rejected upstream.
        if (settings.Follow302 && !settings.Proxy)
        {
            // Resolve with the client's own agent: cloud-drive gateways hand a non-client agent a placeholder
            // document instead of the signed CDN address, and a "resolution" that lands on HTML/JSON is
            // useless to the player (and used to make the filter give up on the redirect entirely).
            var clientUserAgent = request.Headers.UserAgent.ToString();

            var resolved = await _remoteSize.ResolveFinalUrlAsync(
                location,
                TimeSpan.FromSeconds(settings.TimeoutSeconds),
                settings.RequireRange && !forced,
                context.HttpContext.RequestAborted,
                userAgent: clientUserAgent).ConfigureAwait(false);

            if (resolved is { } result)
            {
                if (settings.RequireRange && !forced && !result.AcceptsRanges)
                {
                    return Decision.Skipped(itemId, "no-range-support", item, client, settings);
                }

                if (!result.IsMediaContentType)
                {
                    // The resolution answer is not media. Proxy the original .strm address instead of handing
                    // the client a redirect it cannot play.
                    return Decision.Fallback(
                        itemId,
                        "not-media-content",
                        location,
                        item,
                        client,
                        settings);
                }

                location = result.Url;
            }
            else if (settings.RequireRange && !forced)
            {
                return Decision.Skipped(itemId, "range-unverified", item, client, settings);
            }
            else
            {
                // Nothing usable was resolved. Do not publish the unresolved .strm hop; fetch the bytes through
                // the server (the player then gets a normal 200/206 response it can actually consume).
                return Decision.Fallback(
                    itemId,
                    ResolveFailed,
                    location,
                    item,
                    client,
                    settings);
            }
        }

        if (!StrmDirectRedirect.IsUsableLocation(location, request.Host.Value))
        {
            return Decision.Skipped(itemId, StrmDirectRedirect.SkipInvalidUrl, item, client, settings);
        }

        return new Decision(location, StrmDirectRedirect.Applied, itemId, item, client, settings);
    }

    /// <summary>
    /// Fetches the media through the server and mirrors the upstream response, logging every request.
    /// </summary>
    /// <remarks>
    /// A 302 leaves the client alone with the upstream, so a client that stalls before the first frame is
    /// invisible to the server. This mode puts the server in the middle: the request line, <c>Range</c>,
    /// <c>If-Range</c> and the upstream status/length/latency all become log lines.
    /// </remarks>
    private async Task<IActionResult?> TryProxyAsync(ActionExecutingContext context, Decision decision)
    {
        var request = context.HttpContext.Request;
        var cancellationToken = request.HttpContext.RequestAborted;
        var isHead = HttpMethods.IsHead(request.Method);
        var target = decision.Location!;

        if (!await _remoteSize.CanReachAsync(target, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "FastSTRM: Proxy mode refused to fetch {Host}; enable “Allow requests to private network addresses” for LAN sources",
                HostOf(target));
            return null;
        }

        var range = request.Headers["Range"].ToString();
        var ifRange = request.Headers["If-Range"].ToString();

        // Mirror the client's own headers: some upstreams filter unknown user agents and answer with a stub
        // body instead of the media (observed with a cloud-drive CDN returning a 43-byte JSON "welcome").
        var clientUserAgent = request.Headers.UserAgent.ToString();
        if (string.IsNullOrWhiteSpace(clientUserAgent))
        {
            clientUserAgent = DefaultProxyUserAgent;
        }

        var referer = request.Headers["Referer"].ToString();
        var itemName = decision.Item is null ? "(unknown)" : LogSafe.Name(decision.Item);

        for (var attempt = 1; attempt <= ProxyAttempts; attempt++)
        {
            var started = Stopwatch.GetTimestamp();
            HttpResponseMessage upstream;

            using (var upstreamRequest = new HttpRequestMessage(isHead ? HttpMethod.Head : HttpMethod.Get, target))
            {
                if (!string.IsNullOrEmpty(range))
                {
                    upstreamRequest.Headers.TryAddWithoutValidation("Range", range);
                }

                if (!string.IsNullOrEmpty(ifRange))
                {
                    upstreamRequest.Headers.TryAddWithoutValidation("If-Range", ifRange);
                }

                upstreamRequest.Headers.TryAddWithoutValidation("User-Agent", clientUserAgent);

                if (!string.IsNullOrEmpty(referer))
                {
                    upstreamRequest.Headers.TryAddWithoutValidation("Referer", referer);
                }

                try
                {
                    upstream = await RemoteSizeService.SendStreamingAsync(upstreamRequest, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "FastSTRM: Proxy mode could not reach {Host}", HostOf(target));
                    return null;
                }
            }

            if (!IsMediaResponse(upstream))
            {
                var preview = await ReadPreviewAsync(upstream, cancellationToken).ConfigureAwait(false);

                _logger.LogWarning(
                    "FastSTRM: Proxy got a non-media response for {Name}: {Status} {ContentType} {Preview} (ua={UserAgent}); the upstream is rejecting the request — check User-Agent filtering or link expiry",
                    itemName,
                    (int)upstream.StatusCode,
                    upstream.Content.Headers.ContentType?.ToString() ?? "(none)",
                    preview,
                    LogSafe.Sanitize(clientUserAgent, 48));

                upstream.Dispose();
                return new StatusCodeResult(StatusCodes.Status502BadGateway);
            }

            var length = upstream.Content.Headers.ContentLength;
            var headersMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (isHead)
            {
                LogProxyRequest(request, itemName, decision.Client, range, ifRange, upstream, length, 0, headersMs);
                return new StrmProxyResult(
                    upstream,
                    null,
                    null,
                    _logger,
                    itemName,
                    decision.Client ?? string.Empty,
                    request.Method,
                    Compact(range, "(none)"),
                    0);
            }

            var peek = await PeekFirstByteAsync(upstream, cancellationToken).ConfigureAwait(false);

            if (peek.Chunk is null || peek.Chunk.Length == 0)
            {
                _logger.LogWarning(
                    "FastSTRM: Proxy upstream sent headers but no data for {Name} after {Elapsed}ms (attempt {Attempt}/{Attempts}, range={Range}); retrying",
                    itemName,
                    peek.ElapsedMs,
                    attempt,
                    ProxyAttempts,
                    Compact(range, "(none)"));

                upstream.Dispose();
                continue;
            }

            LogProxyRequest(request, itemName, decision.Client, range, ifRange, upstream, length, peek.ElapsedMs, headersMs);

            return new StrmProxyResult(
                upstream,
                peek.Body,
                peek.Chunk,
                _logger,
                itemName,
                decision.Client ?? string.Empty,
                request.Method,
                Compact(range, "(none)"),
                peek.ElapsedMs);
        }

        _logger.LogError(
            "FastSTRM: Proxy gave up on {Name} after {Attempts} attempts; the upstream accepted the request but never sent a body",
            itemName,
            ProxyAttempts);

        return new StatusCodeResult(StatusCodes.Status502BadGateway);
    }

    private void LogProxyRequest(
        HttpRequest request,
        string itemName,
        string? client,
        string range,
        string ifRange,
        HttpResponseMessage upstream,
        long? length,
        long timeToFirstByteMs,
        long headersMs)
    {
        _logger.LogInformation(
            "FastSTRM proxy: {Method} {Name} client={Client} range={Range} ifRange={IfRange} start={Start} -> {Status} length={Length} ttfb={Ttfb}ms in {Elapsed}ms",
            request.Method,
            itemName,
            LogSafe.Sanitize(client, 48),
            Compact(range, "(none)"),
            Compact(ifRange, "(none)"),
            Compact(GetQuery(request, "startTimeTicks"), "(none)"),
            (int)upstream.StatusCode,
            length,
            timeToFirstByteMs,
            headersMs);
    }

    /// <summary>
    /// Reads the first chunk of the response body under a timeout, so a stalled upstream is detected instead
    /// of hanging until the client gives up (which is what a 24-second "0 bytes sent" looks like).
    /// </summary>
    private static async Task<(Stream? Body, byte[]? Chunk, long ElapsedMs)> PeekFirstByteAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();

        try
        {
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ProxyFirstByteTimeout);

            var buffer = new byte[81920];
            var read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token)
                .ConfigureAwait(false);

            var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (read <= 0)
            {
                return (null, null, elapsed);
            }

            var chunk = new byte[read];
            Buffer.BlockCopy(buffer, 0, chunk, 0, read);
            return (body, chunk, elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, null, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static string Compact(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    /// <summary>
    /// Used only when the client sends no <c>User-Agent</c> at all. Cloud-drive CDNs are known to answer
    /// unknown user agents with a small placeholder body, so the proxy never invents a bot-like UA of its own.
    /// </summary>
    private const string DefaultProxyUserAgent =
        "Mozilla/5.0 (AppleTV; U; CPU OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15";

    private static bool IsMediaResponse(HttpResponseMessage response)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;

        if (string.IsNullOrEmpty(mediaType))
        {
            return true;
        }

        return mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("application/x-mpeg", StringComparison.OrdinalIgnoreCase)
               || mediaType.Contains("matroska", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ReadPreviewAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            return read <= 0
                ? "(empty)"
                : LogSafe.Sanitize(System.Text.Encoding.UTF8.GetString(buffer, 0, read), 160);
        }
        catch (Exception)
        {
            return "(unreadable)";
        }
    }

    private static bool IsForcedProxy(HttpRequest request)
        => IsTrue(GetQuery(request, "faststrm_proxy"));

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid)";

    private static bool TryMatch(ActionExecutingContext context, out bool isAudio, out Guid itemId)
    {
        isAudio = false;
        itemId = Guid.Empty;

        if (context.ActionDescriptor is not ControllerActionDescriptor descriptor)
        {
            return false;
        }

        var controller = descriptor.ControllerName;
        var action = descriptor.ActionName;
        var isOriginalRoute = IsOriginalRoute(context.HttpContext.Request.Path);

        if (string.Equals(controller, "Videos", StringComparison.Ordinal))
        {
            // MediaWarp matches /Videos/{id}/(stream|original) regardless of static and of the exact action
            // name. The Head* variants are matched too because a forced proxy request (faststrm_proxy=1) may
            // arrive as HEAD; every other HEAD is passed through before this point.
            if (!IsStreamAction(action, "GetVideoStream")
                && !IsStreamAction(action, "HeadVideoStream")
                && !isOriginalRoute)
            {
                return false;
            }
        }
        else if (string.Equals(controller, "Audio", StringComparison.Ordinal))
        {
            if (!IsStreamAction(action, "GetAudioStream")
                && !IsStreamAction(action, "HeadAudioStream")
                && !isOriginalRoute)
            {
                return false;
            }

            isAudio = true;
        }
        else
        {
            return false;
        }

        if (descriptor.RouteValues.TryGetValue("itemId", out var routeValue)
            && Guid.TryParse(routeValue, out itemId)
            && itemId != Guid.Empty)
        {
            return true;
        }

        return context.ActionArguments.TryGetValue("itemId", out var argument)
               && argument is Guid parsed
               && (itemId = parsed) != Guid.Empty;
    }

    private static bool IsStreamAction(string action, string prefix)
        => action.StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>
    /// True for the <c>/original</c> and <c>/original.{container}</c> routes, which some clients use for
    /// direct play instead of <c>/stream</c>.
    /// </summary>
    internal static bool IsOriginalRoute(PathString path)
    {
        var value = path.Value;

        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var segment = value[(value.LastIndexOf('/') + 1)..];
        return segment.Equals("original", StringComparison.OrdinalIgnoreCase)
               || segment.StartsWith("original.", StringComparison.OrdinalIgnoreCase);
    }

    private void LogSkip(Decision decision)
    {
        if (decision.Reason is StrmDirectRedirect.SkipDisabled
            or StrmDirectRedirect.SkipNotStatic
            or StrmDirectRedirect.SkipNotStrm
            or StrmDirectRedirect.SkipLiveStream
            or HeadPassthrough
            or "not-stream-route"
            or "not-get")
        {
            return;
        }

        if (!_skipLogged.Mark($"{decision.ItemId:N}|{decision.Reason}|{decision.Client}"))
        {
            return;
        }

        _logger.LogDebug(
            "FastSTRM: STRM direct redirect skipped for {Name}: {Reason} (client={Client})",
            decision.Item is null ? "(unknown)" : LogSafe.Name(decision.Item),
            decision.Reason,
            LogSafe.Sanitize(decision.Client, 48));
    }

    private static string? GetQuery(HttpRequest request, string name)
    {
        foreach (var pair in request.Query)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value.ToString();
            }
        }

        return null;
    }

    private static string? GetMediaSourceId(ActionExecutingContext context, HttpRequest request)
    {
        var value = GetQuery(request, "mediaSourceId");
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        foreach (var argument in context.ActionArguments)
        {
            if (string.Equals(argument.Key, "mediaSourceId", StringComparison.OrdinalIgnoreCase)
                && argument.Value is string fromAction
                && !string.IsNullOrWhiteSpace(fromAction))
            {
                return fromAction;
            }
        }

        return null;
    }

    private static bool IsTrue(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && (string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value.Trim(), "1", StringComparison.Ordinal));

    /// <summary>
    /// Decides whether the request verb may be redirected. Only GET is; HEAD (and anything else) is left to
    /// Jellyfin, matching MediaWarp, because a player probing with HEAD expects a 200 and a 302 there can stop
    /// playback before the GET ever happens. A request the plugin routed to itself is always served.
    /// </summary>
    internal static string? GetMethodSkipReason(string method, bool forced)
    {
        if (HttpMethods.IsGet(method))
        {
            return null;
        }

        if (forced && HttpMethods.IsHead(method))
        {
            return null;
        }

        return HttpMethods.IsHead(method) ? HeadPassthrough : "not-get";
    }

    private readonly record struct Decision(
        string? Location,
        string Reason,
        Guid ItemId,
        BaseItem? Item,
        string? Client,
        StrmDirectRedirect.Settings Settings,
        bool FallbackToProxy = false)
    {
        internal static Decision Skipped(
            Guid itemId,
            string reason,
            BaseItem? item = null,
            string? client = null,
            StrmDirectRedirect.Settings settings = default)
            => new(null, reason, itemId, item, client, settings);

        /// <summary>
        /// The redirect target could not be resolved into something a player can consume. <paramref name="target"/>
        /// is the unresolved address, which the fallback proxy fetches with the client's own headers.
        /// </summary>
        internal static Decision Fallback(
            Guid itemId,
            string reason,
            string target,
            BaseItem? item,
            string? client,
            StrmDirectRedirect.Settings settings)
            => new(target, reason, itemId, item, client, settings, FallbackToProxy: true);
    }
}
