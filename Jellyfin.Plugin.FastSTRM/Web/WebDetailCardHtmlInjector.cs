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

    public const string RatingsScriptId = "faststrm-web-ratings";

    public const string RatingsScriptMarker = "data-jellyfin-ratings";

    public const string RatingsScriptPath = "/Ratings/v1/client.js";

    public const string IconMetadataStylesheetId = "faststrm-web-icon-metadata-css";

    public const string IconMetadataStylesheetUrl = "https://cdn.jsdelivr.net/gh/Druidblack/jellyfin-icon-metadata@main/public-icon.css";

    public const string AbyssThemeStylesheetId = "faststrm-web-abyss-theme-css";

    public const string AbyssThemeStylesheetUrl = "https://cdn.jsdelivr.net/gh/AumGupta/abyss-jellyfin@main/abyss.css";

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

    public static string BuildRatingsScriptTag(string? basePath, string? version)
    {
        var normalizedBase = NormalizeBasePath(basePath);
        var versionSuffix = string.IsNullOrWhiteSpace(version)
            ? string.Empty
            : "?v=" + Uri.EscapeDataString(version.Trim());
        var source = normalizedBase + RatingsScriptPath + versionSuffix;

        return "<script id=\"" + RatingsScriptId + "\" " + RatingsScriptMarker + "=\"true\" src=\""
            + System.Net.WebUtility.HtmlEncode(source)
            + "\" data-faststrm-base=\"" + System.Net.WebUtility.HtmlEncode(normalizedBase)
            + "\" defer></script>";
    }

    public static string BuildIconMetadataStylesheetTag()
        => BuildStylesheetTag(IconMetadataStylesheetId, IconMetadataStylesheetUrl);

    public static string BuildAbyssThemeStylesheetTag()
        => BuildStylesheetTag(AbyssThemeStylesheetId, AbyssThemeStylesheetUrl);

    public static string BuildStylesheetTag(string styleId, string href)
        => "<link id=\"" + styleId + "\" rel=\"stylesheet\" href=\""
            + System.Net.WebUtility.HtmlEncode(href) + "\" />";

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
        => InjectTag(html, scriptTag, scriptId);

    public static string InjectRatingsScript(string html, string scriptTag)
    {
        if (html.IndexOf(RatingsScriptId, StringComparison.OrdinalIgnoreCase) >= 0
            || html.IndexOf(RatingsScriptMarker, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return html;
        }

        return InjectTag(html, scriptTag, RatingsScriptId);
    }

    public static string InjectStylesheet(string html, string stylesheetTag, string styleId)
        => InjectTag(html, stylesheetTag, styleId);

    private static string InjectTag(string html, string tag, string elementId)
    {
        if (html.IndexOf(elementId, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return html;
        }

        var bodyClose = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (bodyClose >= 0)
        {
            return html.Insert(bodyClose, tag + Environment.NewLine);
        }

        var htmlClose = html.LastIndexOf("</html>", StringComparison.OrdinalIgnoreCase);
        if (htmlClose >= 0)
        {
            return html.Insert(htmlClose, tag + Environment.NewLine);
        }

        return html + Environment.NewLine + tag + Environment.NewLine;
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
