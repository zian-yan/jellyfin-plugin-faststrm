using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

internal sealed class StrmDirectRedirectFilter : IAsyncActionFilter
{
    internal const int LogCapacity = 2048;

    internal const string SkipLogThrottleKey = "FastSTRM.StrmDirectRedirect.SkipLogThrottle";

    private const int ProxyAttempts = 2;

        internal const string HeadPassthrough = "head-passthrough";

    internal const string ResolveFailed = "resolve-failed";

    internal const string UnauthorizedReason = "unauthorized-or-missing";

    private static readonly TimeSpan ProxyFirstByteTimeout = TimeSpan.FromSeconds(8);

    private readonly ILibraryManager _libraryManager;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly RemoteSizeService _remoteSize;
    private readonly ILogger<StrmDirectRedirectFilter> _logger;
    private readonly Func<StrmDirectRedirect.Settings> _getSettings;
    private readonly Func<string, CancellationToken, Task<bool>> _canReach;
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _sendUpstream;

    private readonly LogThrottle _redirectLogged;

    private readonly LogThrottle _skipLogged;

    public StrmDirectRedirectFilter(
        ILibraryManager libraryManager,
        IAuthorizationContext authorizationContext,
        RemoteSizeService remoteSize,
        LogThrottle throttle,
        LogThrottle skipThrottle,
        ILogger<StrmDirectRedirectFilter> logger)
        : this(libraryManager, authorizationContext, remoteSize, throttle, skipThrottle, logger,
            () => StrmDirectRedirect.FromConfiguration(Plugin.Instance?.Configuration),
            remoteSize.CanReachAsync, RemoteSizeService.SendStreamingAsync)
    {
    }

    internal StrmDirectRedirectFilter(
        ILibraryManager libraryManager,
        IAuthorizationContext authorizationContext,
        RemoteSizeService remoteSize,
        LogThrottle throttle,
        ILogger<StrmDirectRedirectFilter> logger,
        Func<StrmDirectRedirect.Settings> getSettings,
        Func<string, CancellationToken, Task<bool>> canReach,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendUpstream,
        LogThrottle? skipThrottle = null)
        : this(
            libraryManager,
            authorizationContext,
            remoteSize,
            throttle,
            skipThrottle ?? new LogThrottle(LogCapacity, TimeSpan.FromMinutes(5)),
            logger,
            getSettings,
            canReach,
            sendUpstream)
    {
    }

    private StrmDirectRedirectFilter(
        ILibraryManager libraryManager,
        IAuthorizationContext authorizationContext,
        RemoteSizeService remoteSize,
        LogThrottle throttle,
        LogThrottle skipThrottle,
        ILogger<StrmDirectRedirectFilter> logger,
        Func<StrmDirectRedirect.Settings> getSettings,
        Func<string, CancellationToken, Task<bool>> canReach,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendUpstream)
    {
        _libraryManager = libraryManager;
        _authorizationContext = authorizationContext;
        _remoteSize = remoteSize;
        _redirectLogged = throttle;
        // Independent singleton instance: sharing the redirect throttle let redirect-log
        // keys occupy the same capacity window as skip-log keys, while allocating per filter
        // broke throttling across transient requests.
        _skipLogged = skipThrottle;
        _logger = logger;
        _getSettings = getSettings;
        _canReach = canReach;
        _sendUpstream = sendUpstream;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!TryMatch(context, out var isAudio, out var itemId))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var forced = IsForcedProxy(context.HttpContext.Request);
        var cancellationToken = context.HttpContext.RequestAborted;
        Decision decision;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            decision = await DecideAsync(context, isAudio, itemId, forced).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            context.Result = new EmptyResult();
            return;
        }
        catch (Exception ex)
        {
            if (forced)
            {
                _logger.LogWarning("FastSTRM: Could not evaluate a forced proxy request; refusing native fallback");
                context.Result = new StatusCodeResult(StatusCodes.Status502BadGateway);
                return;
            }

            _logger.LogWarning(
                ex,
                "FastSTRM: STRM direct redirect failed while deciding; falling back to the native stream path");
            await next().ConfigureAwait(false);
            return;
        }

        if (decision.Location is null)
        {
            if (string.Equals(decision.Reason, UnauthorizedReason, StringComparison.Ordinal))
            {
                // The native Jellyfin stream action is not a safe fallback here:
                // on the verified server it answered the same unentitled request
                // with media bytes. Do not call it for an unconfirmed identity.
                context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
                return;
            }

            if (forced)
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

        if (forced || decision.Settings.Proxy || decision.FallbackToProxy)
        {
            IActionResult? proxied = null;

            try
            {
                proxied = await TryProxyAsync(context, decision).ConfigureAwait(false);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                context.Result = new EmptyResult();
                return;
            }
            catch (Exception)
            {
                _logger.LogWarning("FastSTRM: Proxy mode failed while reading the upstream response");
            }

            if (proxied is not null)
            {
                context.Result = proxied;
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                context.Result = new EmptyResult();
                return;
            }

            if (forced)
            {
                _logger.LogWarning("FastSTRM: Forced proxy request failed; refusing native fallback");
                context.Result = new StatusCodeResult(StatusCodes.Status502BadGateway);
                return;
            }

            if (decision.Settings.Proxy)
            {
                await next().ConfigureAwait(false);
                return;
            }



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

    private async Task<Decision> DecideAsync(ActionExecutingContext context, bool isAudio, Guid itemId, bool forced)
    {
        var settings = _getSettings();
        var request = context.HttpContext.Request;

        if (!settings.Enabled)
        {
            return Decision.Skipped(itemId, StrmDirectRedirect.SkipDisabled);
        }



        var isStatic = IsTrue(GetQuery(request, "static"));
        var hasLiveStreamId = !string.IsNullOrEmpty(GetQuery(request, "liveStreamId"));
        var client = LiveTvDirectPlay.DescribeClient(request.Headers);

        AuthorizationInfo? authorization;
        try
        {
            authorization = await _authorizationContext
                .GetAuthorizationInfo(context.HttpContext)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            return Decision.Skipped(itemId, UnauthorizedReason, null, client, settings);
        }

        var user = PlaybackAccess.ResolveUser(authorization);
        var baseItem = PlaybackAccess.GetAuthorizedItem(_libraryManager, itemId, user);
        if (baseItem is null)
        {
            return Decision.Skipped(itemId, UnauthorizedReason, null, client, settings);
        }

        var skipReason = GetMethodSkipReason(request.Method, forced);
        if (skipReason is not null)
        {
            return Decision.Skipped(itemId, skipReason, baseItem, client, settings);
        }

        var mediaSourceId = GetMediaSourceId(context, request);
        var item = StrmDirectRedirect.ResolvePlaybackItem(
            baseItem,
            mediaSourceId,
            id => baseItem is Video video ? video.GetAlternateVersion(id) : null);

        // A base item can be visible while an alternate version is restricted.
        // Check the version that would actually be handed to the client.
        if (item is null || !PlaybackAccess.IsAuthorized(_libraryManager, item, user))
        {
            return Decision.Skipped(itemId, UnauthorizedReason, null, client, settings);
        }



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

        if (settings.Follow302 && !settings.Proxy && !forced)
        {



            var clientUserAgent = request.Headers.UserAgent.ToString();

            var resolved = await _remoteSize.ResolveFinalUrlAsync(
                location,
                TimeSpan.FromSeconds(settings.TimeoutSeconds),
                settings.RequireRange && !forced,
                context.HttpContext.RequestAborted,
                userAgent: clientUserAgent,
                cacheScope: GetCacheScope(context.HttpContext)).ConfigureAwait(false);

            if (resolved is { } result)
            {
                if (settings.RequireRange && !forced && !result.AcceptsRanges)
                {
                    return Decision.Skipped(itemId, "no-range-support", item, client, settings);
                }

                if (!result.IsMediaContentType)
                {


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

    private static string? GetCacheScope(HttpContext context)
    {
        var identity = context.User?.Identity;
        if (identity is not { IsAuthenticated: true } || string.IsNullOrWhiteSpace(identity.Name))
        {
            return null;
        }

        return string.Join(
            "\u0001",
            identity.AuthenticationType ?? string.Empty,
            identity.Name,
            context.Request.Headers["X-Emby-Device-Id"].ToString());
    }

    private async Task<IActionResult?> TryProxyAsync(ActionExecutingContext context, Decision decision)
    {
        var request = context.HttpContext.Request;
        var cancellationToken = request.HttpContext.RequestAborted;
        var isHead = HttpMethods.IsHead(request.Method);
        var target = decision.Location!;

        var range = request.Headers["Range"].ToString();
        var ifRange = request.Headers["If-Range"].ToString();



        var clientUserAgent = request.Headers.UserAgent.ToString();
        if (string.IsNullOrWhiteSpace(clientUserAgent))
        {
            clientUserAgent = DefaultProxyUserAgent;
        }

        var itemName = decision.Item is null ? "(unknown)" : LogSafe.Name(decision.Item);

        for (var attempt = 1; attempt <= ProxyAttempts; attempt++)
        {
            var started = Stopwatch.GetTimestamp();
            HttpResponseMessage upstream;

            using (var headersCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var upstreamRequest = new HttpRequestMessage(isHead ? HttpMethod.Head : HttpMethod.Get, target))
            {
                headersCts.CancelAfter(TimeSpan.FromSeconds(decision.Settings.TimeoutSeconds));

                if (!string.IsNullOrEmpty(range))
                {
                    upstreamRequest.Headers.TryAddWithoutValidation("Range", range);
                }

                if (!string.IsNullOrEmpty(ifRange))
                {
                    upstreamRequest.Headers.TryAddWithoutValidation("If-Range", ifRange);
                }

                upstreamRequest.Headers.TryAddWithoutValidation("User-Agent", clientUserAgent);

                try
                {
                    if (attempt == 1)
                    {
                        var allowed = await _canReach(target, headersCts.Token).ConfigureAwait(false);
                        // The preflight can report a cancelled DNS lookup as an unreachable host.
                        headersCts.Token.ThrowIfCancellationRequested();
                        if (!allowed)
                        {
                            _logger.LogWarning(
                                "FastSTRM: Proxy mode refused to fetch {Host}; enable “Allow requests to private network addresses” for LAN sources",
                                HostOf(target));
                            return null;
                        }
                    }

                    upstream = await _sendUpstream(upstreamRequest, headersCts.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception) when (headersCts.IsCancellationRequested)
                {
                    _logger.LogWarning("FastSTRM: Proxy timed out waiting for upstream response headers");
                    return new StatusCodeResult(StatusCodes.Status504GatewayTimeout);
                }
                catch (Exception)
                {
                    _logger.LogWarning("FastSTRM: Proxy mode could not reach the upstream host");
                    return null;
                }
            }

            var transferred = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rangeNotSatisfiable = upstream.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable;
                if (!rangeNotSatisfiable && (!upstream.IsSuccessStatusCode || !IsMediaResponse(upstream)))
                {
                    _logger.LogWarning(
                        "FastSTRM: Proxy got an unsuccessful or non-media response for {Name}: {Status} {ContentType}",
                        itemName,
                        (int)upstream.StatusCode,
                        upstream.Content.Headers.ContentType?.ToString() ?? "(none)");
                    return new StatusCodeResult(StatusCodes.Status502BadGateway);
                }

                var length = upstream.Content.Headers.ContentLength;
                var headersMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                (Stream? Body, byte[]? Chunk, long ElapsedMs) peek = default;
                if (!isHead && !rangeNotSatisfiable)
                {
                    peek = await PeekFirstByteAsync(upstream, cancellationToken).ConfigureAwait(false);
                    if (peek.Chunk is not { Length: > 0 })
                    {
                        _logger.LogWarning(
                            "FastSTRM: Proxy upstream sent headers but no data for {Name} after {Elapsed}ms (attempt {Attempt}/{Attempts}, range={Range}); retrying",
                            itemName,
                            peek.ElapsedMs,
                            attempt,
                            ProxyAttempts,
                            Compact(range, "(none)"));
                        continue;
                    }
                }

                LogProxyRequest(request, itemName, decision.Client, range, ifRange, upstream, length, peek.ElapsedMs, headersMs);
                var result = new StrmProxyResult(
                    upstream,
                    peek.Body,
                    peek.Chunk,
                    _logger,
                    itemName,
                    decision.Client ?? string.Empty,
                    request.Method,
                    Compact(range, "(none)"),
                    peek.ElapsedMs);
                transferred = true;
                return result;
            }
            finally
            {
                if (!transferred)
                {
                    upstream.Dispose();
                }
            }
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

    private static async Task<(Stream? Body, byte[]? Chunk, long ElapsedMs)> PeekFirstByteAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        Stream? body = null;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ProxyFirstByteTimeout);
            body = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);

            var buffer = new byte[81920];
            var read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token)
                .ConfigureAwait(false);

            var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (read <= 0)
            {
                await body.DisposeAsync().ConfigureAwait(false);
                return (null, null, elapsed);
            }

            var chunk = new byte[read];
            Buffer.BlockCopy(buffer, 0, chunk, 0, read);
            return (body, chunk, elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await DisposeBodyAsync(body).ConfigureAwait(false);
            return (null, null, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch
        {
            await DisposeBodyAsync(body).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task DisposeBodyAsync(Stream? body)
    {
        if (body is null)
        {
            return;
        }

        try
        {
            await body.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static string Compact(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        private const string DefaultProxyUserAgent =
        "Mozilla/5.0 (AppleTV; U; CPU OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15";

    private static bool IsMediaResponse(HttpResponseMessage response)
    {
        var contentType = response.Content.Headers.ContentType;
        var mediaType = contentType?.MediaType;

        if (string.IsNullOrEmpty(mediaType))
        {
            return true;
        }

        return mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase)
               || mediaType.StartsWith("application/x-mpeg", StringComparison.OrdinalIgnoreCase)
               || mediaType.Contains("matroska", StringComparison.OrdinalIgnoreCase)
               || (response.StatusCode == HttpStatusCode.PartialContent
                   && mediaType.Equals("multipart/byteranges", StringComparison.OrdinalIgnoreCase)
                   && contentType!.Parameters.Any(parameter =>
                       parameter.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase)
                       && !string.IsNullOrWhiteSpace(parameter.Value?.Trim('"'))));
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
