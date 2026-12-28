using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

        var configuration = Plugin.Instance?.Configuration;
        var injectCard = configuration?.EnableWebIntroOutroCard == true;
        var injectExternalPlayers = configuration?.EnableWebExternalPlayers == true;
        var injectSeriesProbe = configuration?.EnableWebSeriesProbe == true;
        if (!injectCard && !injectExternalPlayers && !injectSeriesProbe)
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
            if (injectCard)
            {
                var cardTag = WebDetailCardHtmlInjector.BuildScriptTag(basePath, WebDetailCardAssets.ScriptVersion);
                rewritten = WebDetailCardHtmlInjector.InjectScript(
                    rewritten,
                    cardTag,
                    WebDetailCardHtmlInjector.CardScriptId);
            }

            if (injectExternalPlayers)
            {
                var externalPlayersTag = WebDetailCardHtmlInjector.BuildExternalPlayersScriptTag(basePath, WebDetailCardAssets.ExternalPlayersScriptVersion);
                rewritten = WebDetailCardHtmlInjector.InjectScript(
                    rewritten,
                    externalPlayersTag,
                    WebDetailCardHtmlInjector.ExternalPlayersScriptId);
            }

            if (injectSeriesProbe)
            {
                var seriesProbeTag = WebDetailCardHtmlInjector.BuildSeriesProbeScriptTag(basePath, WebDetailCardAssets.SeriesProbeScriptVersion);
                rewritten = WebDetailCardHtmlInjector.InjectScript(
                    rewritten,
                    seriesProbeTag,
                    WebDetailCardHtmlInjector.SeriesProbeScriptId);
            }

            if (!string.Equals(rewritten, html, StringComparison.Ordinal)
                && Interlocked.Exchange(ref _injectedLogged, 1) == 0)
            {
                _logger.LogInformation(
                    "FastSTRM: injected the Web detail page scripts into jellyfin-web index.html");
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
}
