using System;

namespace FastSTRM.Web;

internal static class WebDetailCardHtmlInjector
{
    public const string CardScriptId = "faststrm-web-card";

    public const string CardScriptPath = "/FastStrm/Web/introOutroCard.js";

    public const string ExternalPlayersScriptId = "faststrm-web-external-players";

    public const string ExternalPlayersScriptPath = "/FastStrm/Web/embyLaunchPotplayer.js";

    public const string SeriesProbeScriptId = "faststrm-web-series-probe";

    public const string SeriesProbeScriptPath = "/FastStrm/Web/seriesProbeCard.js";

    public static bool TryGetWebBasePath(string? requestPath, out string basePath)
    {
        basePath = string.Empty;

        if (string.IsNullOrEmpty(requestPath))
        {
            return false;
        }

        string suffix;
        if (requestPath.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase))
        {
            suffix = "/web/index.html";
        }
        else if (requestPath.EndsWith("/web/", StringComparison.OrdinalIgnoreCase))
        {
            suffix = "/web/";
        }
        else if (requestPath.EndsWith("/web", StringComparison.OrdinalIgnoreCase))
        {
            suffix = "/web";
        }
        else
        {
            return false;
        }

        basePath = requestPath.Substring(0, requestPath.Length - suffix.Length);
        if (basePath.Length > 0 && basePath[0] != '/')
        {
            basePath = "/" + basePath;
        }

        return true;
    }

    public static string BuildScriptTag(string? basePath, string? version)
        => BuildScriptTag(basePath, version, CardScriptId, CardScriptPath);

    public static string BuildExternalPlayersScriptTag(string? basePath, string? version)
        => BuildScriptTag(basePath, version, ExternalPlayersScriptId, ExternalPlayersScriptPath);

    public static string BuildSeriesProbeScriptTag(string? basePath, string? version)
        => BuildScriptTag(basePath, version, SeriesProbeScriptId, SeriesProbeScriptPath);

    private static string BuildScriptTag(
        string? basePath,
        string? version,
        string scriptId,
        string scriptPath)
    {
        var normalizedBase = NormalizeBasePath(basePath);
        var versionSuffix = string.IsNullOrWhiteSpace(version)
            ? string.Empty
            : "?v=" + Uri.EscapeDataString(version.Trim());
        var source = normalizedBase + scriptPath + versionSuffix;

        return "<script id=\"" + scriptId + "\" src=\"" + System.Net.WebUtility.HtmlEncode(source)
            + "\" data-faststrm-base=\"" + System.Net.WebUtility.HtmlEncode(normalizedBase)
            + "\" defer></script>";
    }

    public static string InjectScript(string html, string scriptTag, string scriptId)
    {
        if (html.IndexOf(scriptId, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return html;
        }

        var bodyClose = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (bodyClose >= 0)
        {
            return html.Insert(bodyClose, scriptTag + Environment.NewLine);
        }

        var htmlClose = html.LastIndexOf("</html>", StringComparison.OrdinalIgnoreCase);
        if (htmlClose >= 0)
        {
            return html.Insert(htmlClose, scriptTag + Environment.NewLine);
        }

        return html + Environment.NewLine + scriptTag + Environment.NewLine;
    }

    private static string NormalizeBasePath(string? basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath) || basePath == "/")
        {
            return string.Empty;
        }

        var normalized = basePath.Trim().TrimEnd('/');
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        return normalized[0] == '/' ? normalized : "/" + normalized;
    }
}
