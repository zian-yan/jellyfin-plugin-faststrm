using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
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

        if (decision.Settings.Proxy)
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

        var isHead = HttpMethods.IsHead(request.Method);
        if (!HttpMethods.IsGet(request.Method) && !(isHead && settings.Proxy))
        {
            return Decision.Skipped(itemId, "not-get");
        }

        var isStatic = IsTrue(GetQuery(request, "static"));
        var hasLiveStreamId = !string.IsNullOrEmpty(GetQuery(request, "liveStreamId"));
        var client = LiveTvDirectPlay.DescribeClient(
            request.Headers["X-Emby-Client"].ToString(),
            request.Headers.UserAgent.ToString());

        var item = _libraryManager.GetItemById(itemId);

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

        if (settings.Follow302)
        {
            var resolved = await _remoteSize.ResolveFinalUrlAsync(
                location,
                TimeSpan.FromSeconds(settings.TimeoutSeconds),
                settings.RequireRange && !forced,
                context.HttpContext.RequestAborted).ConfigureAwait(false);

            if (resolved is { } result)
            {
                if (settings.RequireRange && !forced && !result.AcceptsRanges)
                {
                    return Decision.Skipped(itemId, "no-range-support", item, client, settings);
                }

                if (!result.IsMediaContentType)
                {
                    return Decision.Skipped(itemId, "not-media-content", item, client, settings);
                }

                location = result.Url;
            }
            else if (settings.RequireRange && !forced)
            {
                return Decision.Skipped(itemId, "range-unverified", item, client, settings);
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

        using var upstreamRequest = new HttpRequestMessage(isHead ? HttpMethod.Head : HttpMethod.Get, target);

        var range = request.Headers["Range"].ToString();
        if (!string.IsNullOrEmpty(range))
        {
            upstreamRequest.Headers.TryAddWithoutValidation("Range", range);
        }

        var ifRange = request.Headers["If-Range"].ToString();
        if (!string.IsNullOrEmpty(ifRange))
        {
            upstreamRequest.Headers.TryAddWithoutValidation("If-Range", ifRange);
        }

        upstreamRequest.Headers.TryAddWithoutValidation("User-Agent", "FastSTRM/3.11 (+jellyfin)");

        var started = Stopwatch.GetTimestamp();
        HttpResponseMessage upstream;

        try
        {
            upstream = await _remoteSize.SendStreamingAsync(upstreamRequest, cancellationToken).ConfigureAwait(false);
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

        var length = upstream.Content.Headers.ContentLength;

        _logger.LogInformation(
            "FastSTRM proxy: {Method} {Name} client={Client} range={Range} ifRange={IfRange} start={Start} -> {Status} length={Length} in {Elapsed}ms",
            request.Method,
            decision.Item is null ? "(unknown)" : LogSafe.Name(decision.Item),
            LogSafe.Sanitize(decision.Client, 48),
            Compact(range, "(none)"),
            Compact(ifRange, "(none)"),
            Compact(GetQuery(request, "startTimeTicks"), "(none)"),
            (int)upstream.StatusCode,
            length,
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        return new StrmProxyResult(
            upstream,
            _logger,
            decision.Item is null ? "(unknown)" : LogSafe.Name(decision.Item),
            decision.Client ?? string.Empty,
            request.Method,
            Compact(range, "(none)"),
            hasBody: !isHead);
    }

    private static string Compact(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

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

        if (string.Equals(controller, "Videos", StringComparison.Ordinal))
        {
            if (!string.Equals(action, "GetVideoStream", StringComparison.Ordinal)
                && !string.Equals(action, "GetVideoStreamByContainer", StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (string.Equals(controller, "Audio", StringComparison.Ordinal))
        {
            if (!string.Equals(action, "GetAudioStream", StringComparison.Ordinal)
                && !string.Equals(action, "GetAudioStreamByContainer", StringComparison.Ordinal))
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

    private void LogSkip(Decision decision)
    {
        if (decision.Reason is StrmDirectRedirect.SkipDisabled
            or StrmDirectRedirect.SkipNotStatic
            or StrmDirectRedirect.SkipNotStrm
            or StrmDirectRedirect.SkipLiveStream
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

    private static bool IsTrue(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && (string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value.Trim(), "1", StringComparison.Ordinal));

    private readonly record struct Decision(
        string? Location,
        string Reason,
        Guid ItemId,
        BaseItem? Item,
        string? Client,
        StrmDirectRedirect.Settings Settings)
    {
        internal static Decision Skipped(
            Guid itemId,
            string reason,
            BaseItem? item = null,
            string? client = null,
            StrmDirectRedirect.Settings settings = default)
            => new(null, reason, itemId, item, client, settings);
    }
}
