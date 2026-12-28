using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using FastSTRM.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FastSTRM.AccessControl;

internal sealed class AccessControlMiddleware
{
    private const string ErrorCode = "faststrm.access_denied";

    private const string ChineseMessage = "访问被拒绝：当前客户端不允许通过此域名访问。";

    private const string EnglishMessage = "Access denied: this client is not allowed to access this domain.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly RequestDelegate _next;

    private readonly ILogger<AccessControlMiddleware> _logger;

    private readonly LogThrottle _throttle;

    private readonly IAccessControlConfigurationProvider _configuration;

    public AccessControlMiddleware(
        RequestDelegate next,
        ILogger<AccessControlMiddleware> logger,
        LogThrottle throttle,
        IAccessControlConfigurationProvider configuration)
    {
        _next = next;
        _logger = logger;
        _throttle = throttle;
        _configuration = configuration;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var configuration = _configuration.Current;
        if (configuration?.EnableAccessControl != true)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var host = context.Request.Host.Host;
        if (string.IsNullOrWhiteSpace(host))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var clients = ClientIdentity.Collect(context.Request.Headers);
        var decision = AccessControlPolicy.Evaluate(configuration, host, clients);

        if (decision.InvalidRules > 0 && _throttle.Mark("access-control:invalid"))
        {
            _logger.LogWarning(
                "FastSTRM: skipped {Count} invalid access-control rule(s)",
                decision.InvalidRules);
        }

        if (decision.SkippedRules > 0 && _throttle.Mark("access-control:over-limit"))
        {
            _logger.LogWarning(
                "FastSTRM: ignored {Count} access-control rule(s) beyond the {Limit}-rule limit; reduce the rule count so all of them apply",
                decision.SkippedRules,
                AccessControlPolicy.MaxRules);
        }

        if (!decision.Blocked || decision.Match is null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        await DenyAsync(context, decision.Match).ConfigureAwait(false);
    }

    private async Task DenyAsync(HttpContext context, AccessControlMatch match)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.Headers["Cache-Control"] = "no-store";

        // Never include the request-supplied client text in this shared,
        // bounded throttle key: an untrusted client could otherwise flood the
        // table with unique values and evict everyone else's categories.
        var key = "access-control:blocked:"
            + match.RuleId.ToString("N")
            + ":"
            + match.Domain
            + ":"
            + LogSafe.Sanitize(match.ConfiguredClient, 64);
        if (_throttle.Mark(key))
        {
            _logger.LogInformation(
                "FastSTRM: blocked client {Client} on {Host} by access rule {Rule}",
                LogSafe.Sanitize(match.Client, 48),
                LogSafe.Sanitize(match.Domain, 80),
                LogSafe.Sanitize(match.RuleName, 48));
        }

        var message = PrefersChinese(context.Request.Headers.AcceptLanguage)
            ? ChineseMessage
            : EnglishMessage;
        await context.Response.WriteAsJsonAsync(
                new AccessDeniedResponse(ErrorCode, message),
                JsonOptions,
                context.RequestAborted)
            .ConfigureAwait(false);
    }

    private static bool PrefersChinese(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage))
        {
            return false;
        }

        var bestQuality = 0d;
        var bestIsChinese = false;
        foreach (var part in acceptLanguage.Split(','))
        {
            var segments = part.Split(';');
            var language = segments[0].Trim();
            if (language.Length == 0 || language == "*")
            {
                continue;
            }

            var quality = 1d;
            for (var i = 1; i < segments.Length; i++)
            {
                var parameter = segments[i].Trim();
                if (parameter.Length >= 2
                    && parameter.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                    && double.TryParse(
                        parameter.AsSpan(2),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var parsed)
                    && parsed is >= 0 and <= 1)
                {
                    quality = parsed;
                    break;
                }
            }

            if (quality <= 0)
            {
                continue;
            }

            var isChinese = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            if (quality > bestQuality || (quality == bestQuality && isChinese && !bestIsChinese))
            {
                bestQuality = quality;
                bestIsChinese = isChinese;
            }
        }

        return bestQuality > 0 && bestIsChinese;
    }

    private sealed record AccessDeniedResponse(string Error, string Message);
}
