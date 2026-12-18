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

        var key = "access-control:blocked:"
            + match.RuleId.ToString("N")
            + ":"
            + match.Domain
            + ":"
            + LogSafe.Sanitize(match.Client, 64);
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

        foreach (var part in acceptLanguage.Split(','))
        {
            var language = part.Split(';')[0].Trim();
            if (language.Length == 0)
            {
                continue;
            }

            return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private sealed record AccessDeniedResponse(string Error, string Message);
}
