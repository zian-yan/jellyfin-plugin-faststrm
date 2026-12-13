using System;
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

/// <summary>
/// Turns a static <c>.strm</c> stream request into a 302 to the remote URL, so the client fetches
/// the media directly from storage instead of Jellyfin relaying every byte.
/// <para>
/// The filter replaces the body of Jellyfin's stream action. It inherits that action's
/// authorization metadata; Jellyfin's <c>/Videos|Audio/{id}/stream</c> actions currently have
/// no <c>[Authorize]</c> attribute, so the 302 exposes the same item-id reachability as the
/// native relay. Keep that in mind when the remote URL is a long-lived or replayable signature.
/// No extra endpoint or token scheme is introduced here.
/// </para>
/// <para>
/// Any doubt (transcode request, blacklisted client, invalid URL, probe failure) falls through
/// to the native pipeline; playback must never break because of this filter.
/// </para>
/// </summary>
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
            LogSkip(decision);
            await next().ConfigureAwait(false);
            return;
        }

        // A 302 has no body, so no Content-Type is set. The client repeats its Range request
        // against the remote URL, which must serve Accept-Ranges/Content-Type itself.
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
        if (!settings.Enabled)
        {
            return Decision.Skipped(itemId, StrmDirectRedirect.SkipDisabled);
        }

        var request = context.HttpContext.Request;
        if (!HttpMethods.IsGet(request.Method))
        {
            return Decision.Skipped(itemId, "not-get");
        }

        var isStatic = IsTrue(GetQuery(request, "static"));
        var hasLiveStreamId = !string.IsNullOrEmpty(GetQuery(request, "liveStreamId"));
        var client = LiveTvDirectPlay.DescribeClient(
            request.Headers["X-Emby-Client"].ToString(),
            request.Headers.UserAgent.ToString());

        var item = _libraryManager.GetItemById(itemId);

        if (!StrmDirectRedirect.TryBuild(
                item,
                client,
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
                settings.RequireRange,
                context.HttpContext.RequestAborted).ConfigureAwait(false);

            if (resolved is { } result)
            {
                if (settings.RequireRange && !result.AcceptsRanges)
                {
                    return Decision.Skipped(itemId, "no-range-support", item, client, settings);
                }

                if (!result.IsMediaContentType)
                {
                    return Decision.Skipped(itemId, "not-media-content", item, client, settings);
                }

                location = result.Url;
            }
            else if (settings.RequireRange)
            {
                // The caller asked for Range verification and the probe could not provide it,
                // so keep the native server path instead of redirecting blindly.
                return Decision.Skipped(itemId, "range-unverified", item, client, settings);
            }
        }

        if (!StrmDirectRedirect.IsUsableLocation(location, request.Host.Value))
        {
            return Decision.Skipped(itemId, StrmDirectRedirect.SkipInvalidUrl, item, client, settings);
        }

        return new Decision(location, StrmDirectRedirect.Applied, itemId, item, client, settings);
    }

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
            && Guid.TryParse(routeValue, out itemId))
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
