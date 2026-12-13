using System;
using System.Threading.Tasks;
using FastSTRM.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

/// <summary>
/// Rejects subtitle stream requests from blacklisted clients.
/// </summary>
/// <remarks>
/// Hiding subtitle streams in <c>PlaybackInfo</c> stops the client from asking in the first place; this
/// filter also rejects a remembered <c>DeliveryUrl</c> so the extraction ffmpeg never runs for that client.
/// Only the routes that actually produce subtitle bytes are matched, so subtitle management (upload, delete,
/// remote search) keeps working.
/// </remarks>
internal sealed class SubtitleBlockFilter : IAsyncActionFilter
{
    private const int LogCapacity = 2048;

    private readonly ILogger<SubtitleBlockFilter> _logger;

    private readonly MarkerSet<string> _blocked = new(LogCapacity);

    public SubtitleBlockFilter(ILogger<SubtitleBlockFilter> logger) => _logger = logger;

    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!TryMatch(context, out var action))
        {
            return next();
        }

        var request = context.HttpContext.Request;
        var client = LiveTvDirectPlay.DescribeClient(
            request.Headers["X-Emby-Client"].ToString(),
            request.Headers.UserAgent.ToString());

        var settings = SubtitlePolicy.FromConfiguration(Plugin.Instance?.Configuration);
        if (!SubtitlePolicy.ShouldBlock(client, settings))
        {
            return next();
        }

        context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);

        if (_blocked.Mark($"{client}|{action}"))
        {
            _logger.LogInformation(
                "FastSTRM: Blocked a subtitle stream request from {Client} ({Action})",
                LogSafe.Sanitize(client, 48),
                action);
        }

        return Task.CompletedTask;
    }

    internal static bool TryMatch(ActionExecutingContext context, out string action)
    {
        action = string.Empty;

        if (context.ActionDescriptor is not ControllerActionDescriptor descriptor
            || !IsSubtitleStreamAction(descriptor.ControllerName, descriptor.ActionName))
        {
            return false;
        }

        action = descriptor.ActionName;
        return true;
    }

    /// <summary>
    /// True for the actions that produce subtitle bytes: <c>GetSubtitle</c>, <c>GetSubtitleWithTicks</c> and
    /// <c>GetSubtitlePlaylist</c>. Subtitle management (upload, delete, remote search) is left alone.
    /// </summary>
    internal static bool IsSubtitleStreamAction(string? controller, string? action)
        => string.Equals(controller, "Subtitle", StringComparison.Ordinal)
           && action is not null
           && action.StartsWith("GetSubtitle", StringComparison.Ordinal);
}
