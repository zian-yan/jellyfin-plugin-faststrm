using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Web;

public sealed class WebDetailCardInjectionStartupFilter : IStartupFilter
{
    private readonly ILogger<WebDetailCardInjectionStartupFilter> _logger;
    private int _injectedLogged;

    public WebDetailCardInjectionStartupFilter(ILogger<WebDetailCardInjectionStartupFilter> logger)
        => _logger = logger;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        RatingsRuntimeState.MarkMiddlewareMounted();
        return app =>
        {
            app.Use(InvokeAsync);
            next(app);
        };
    }

    private async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (!HttpMethods.IsGet(context.Request.Method)
            || !WebDetailCardHtmlInjector.TryGetWebBasePath(context.Request.Path.Value, out var pathBase))
        {
            await next().ConfigureAwait(false);
            return;
        }

        RatingsRuntimeState.MarkIndexRequest(RatingsLogText.Clean(context.Request.Path.Value));

        var configuration = Plugin.Instance?.Configuration;
        var ratingsEnabled = configuration?.GetRatingsConfiguration().EnableWebInjection == true;
        if (!ratingsEnabled)
        {
            RatingsRuntimeState.MarkInjectionDisabled();
        }

        if (!HasEnabledInjection(configuration))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var basePath = string.IsNullOrEmpty(pathBase)
            ? context.Request.PathBase.Value ?? string.Empty
            : pathBase;

        context.Request.Headers.Remove("Accept-Encoding");
        context.Request.Headers.Remove("Range");
        context.Request.Headers.Remove("If-Range");
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");

        var originalBody = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await next().ConfigureAwait(false);
        }
        catch
        {
            context.Response.Body = originalBody;
            throw;
        }

        context.Response.Body = originalBody;
        buffer.Position = 0;

        var contentEncoding = context.Response.Headers["Content-Encoding"].ToString();
        var isHtml = context.Response.StatusCode == StatusCodes.Status200OK
            && (context.Response.ContentType?.Contains("text/html", StringComparison.OrdinalIgnoreCase) ?? false)
            && (string.IsNullOrEmpty(contentEncoding)
                || string.Equals(contentEncoding, "identity", StringComparison.OrdinalIgnoreCase));

        if (!isHtml)
        {
            await buffer.CopyToAsync(originalBody, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        string html;
        using (var reader = new StreamReader(
                   buffer,
                   Encoding.UTF8,
                   detectEncodingFromByteOrderMarks: true,
                   bufferSize: 1024,
                   leaveOpen: true))
        {
            html = await reader.ReadToEndAsync(context.RequestAborted).ConfigureAwait(false);
        }

        var rewritten = html;
        try
        {
            rewritten = RewriteHtml(rewritten, basePath, configuration);
            if (ratingsEnabled)
            {
                var hadRatingsBefore =
                    html.IndexOf(WebDetailCardHtmlInjector.RatingsScriptId, StringComparison.OrdinalIgnoreCase) >= 0
                    || html.IndexOf(WebDetailCardHtmlInjector.RatingsScriptMarker, StringComparison.OrdinalIgnoreCase) >= 0;
                var hasRatingsAfter =
                    rewritten.IndexOf(WebDetailCardHtmlInjector.RatingsScriptId, StringComparison.OrdinalIgnoreCase) >= 0
                    || rewritten.IndexOf(WebDetailCardHtmlInjector.RatingsScriptMarker, StringComparison.OrdinalIgnoreCase) >= 0;

                if (hasRatingsAfter)
                {
                    RatingsRuntimeState.MarkInjectionActive();
                    if (!hadRatingsBefore)
                    {
                        RatingsRuntimeState.MarkPatched();
                    }
                }
            }

            if (!string.Equals(rewritten, html, StringComparison.Ordinal)
                && Interlocked.Exchange(ref _injectedLogged, 1) == 0)
            {
                _logger.LogInformation(
                    "FastSTRM: injected the Web assets into jellyfin-web index.html");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "FastSTRM: Web detail card injection failed; serving the original page");
        }

        var bytes = Encoding.UTF8.GetBytes(rewritten);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength = bytes.Length;
        context.Response.Headers.Remove("ETag");
        context.Response.Headers.Remove("Last-Modified");
        context.Response.Headers.Remove("Accept-Ranges");
        await originalBody.WriteAsync(bytes, 0, bytes.Length, context.RequestAborted).ConfigureAwait(false);
    }

    internal static bool HasEnabledInjection(PluginConfiguration? configuration)
        => configuration is not null
            && (configuration.EnableWebIntroOutroCard
                || configuration.EnableWebExternalPlayers
                || configuration.EnableWebSeriesProbe
                || configuration.EnableWebIconMetadataCss
                || configuration.EnableWebAbyssThemeCss
                || configuration.GetRatingsConfiguration().EnableWebInjection);

    internal static string RewriteHtml(string html, string basePath, PluginConfiguration? configuration)
    {
        if (configuration is null)
        {
            return html;
        }

        var rewritten = html;
        if (configuration.EnableWebIconMetadataCss)
        {
            rewritten = WebDetailCardHtmlInjector.InjectStylesheet(
                rewritten,
                WebDetailCardHtmlInjector.BuildIconMetadataStylesheetTag(),
                WebDetailCardHtmlInjector.IconMetadataStylesheetId);
        }

        if (configuration.EnableWebAbyssThemeCss)
        {
            rewritten = WebDetailCardHtmlInjector.InjectStylesheet(
                rewritten,
                WebDetailCardHtmlInjector.BuildAbyssThemeStylesheetTag(),
                WebDetailCardHtmlInjector.AbyssThemeStylesheetId);
            rewritten = WebDetailCardHtmlInjector.InjectStylesheet(
                rewritten,
                WebDetailCardHtmlInjector.BuildAbyssDashboardFixStyleTag(),
                WebDetailCardHtmlInjector.AbyssDashboardFixStyleId);
        }

        if (configuration.EnableWebIntroOutroCard)
        {
            var cardTag = WebDetailCardHtmlInjector.BuildScriptTag(basePath, WebDetailCardAssets.ScriptVersion);
            rewritten = WebDetailCardHtmlInjector.InjectScript(
                rewritten,
                cardTag,
                WebDetailCardHtmlInjector.CardScriptId);
        }

        if (configuration.EnableWebExternalPlayers)
        {
            var externalPlayersTag = WebDetailCardHtmlInjector.BuildExternalPlayersScriptTag(basePath, WebDetailCardAssets.ExternalPlayersScriptVersion);
            rewritten = WebDetailCardHtmlInjector.InjectScript(
                rewritten,
                externalPlayersTag,
                WebDetailCardHtmlInjector.ExternalPlayersScriptId);
        }

        if (configuration.EnableWebSeriesProbe)
        {
            var seriesProbeTag = WebDetailCardHtmlInjector.BuildSeriesProbeScriptTag(basePath, WebDetailCardAssets.SeriesProbeScriptVersion);
            rewritten = WebDetailCardHtmlInjector.InjectScript(
                rewritten,
                seriesProbeTag,
                WebDetailCardHtmlInjector.SeriesProbeScriptId);
        }

        if (configuration.GetRatingsConfiguration().EnableWebInjection)
        {
            var ratingsTag = WebDetailCardHtmlInjector.BuildRatingsScriptTag(basePath, WebDetailCardAssets.RatingsScriptVersion);
            rewritten = WebDetailCardHtmlInjector.InjectRatingsScript(rewritten, ratingsTag);
        }

        return rewritten;
    }
}
