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

    public const string AbyssDashboardFixStyleId = "faststrm-web-abyss-dashboard-fix";

    private const string AbyssDashboardFixCss =
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper," +
        "html[data-theme=\"dark\"] .MuiDrawer-paper.MuiDrawer-paperAnchorDockedLeft," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper{" +
        "left:0!important;top:0!important;bottom:0!important;width:240px!important;" +
        "min-width:0!important;max-width:240px!important;max-height:none!important;" +
        "border-radius:0!important;border:0!important;" +
        "border-right:1px solid rgba(var(--abyss-accent,245,245,247),0.16)!important;" +
        "padding:0 0 4.2rem 0!important;box-sizing:border-box!important;overflow-x:hidden!important;" +
        "}" +
        "body.dashboardDocument .MuiDrawer-modal .MuiDrawer-paper{" +
        "max-width:calc(100vw - 48px)!important;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemButton-root," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemButton-root{" +
        "margin:2px 8px;padding:6px 10px!important;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemIcon-root," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemIcon-root{" +
        "padding:6px;min-width:auto;margin-right:10px;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root{" +
        "min-width:0;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root .MuiTypography-root," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root .MuiTypography-root{" +
        "font-size:0.92rem;line-height:1.35;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root .MuiTypography-h6," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root .MuiTypography-h6{" +
        "font-size:1rem;line-height:1.3;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root .MuiListItemText-secondary," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-root .MuiListItemText-secondary{" +
        "font-size:0.78rem;line-height:1.25;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-inset," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListItemText-inset{" +
        "padding-left:36px;" +
        "}" +
        "html[data-theme=\"dark\"] .MuiDrawer-docked .MuiDrawer-paper .MuiListSubheader-root," +
        "body.dashboardDocument .MuiDrawer-docked .MuiDrawer-paper .MuiListSubheader-root{" +
        "position:static;margin:0.55em 0 0.15em;font-size:0.8rem;line-height:2;" +
        "}" +
        "body.dashboardDocument .button-submit{" +
        "position:static!important;bottom:auto!important;margin-top:0!important;" +
        "}" +
        "body.dashboardDocument .raised.button-submit.emby-button.show-focus:focus{" +
        "margin-top:0!important;margin-bottom:0!important;" +
        "}";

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

    public static string BuildAbyssDashboardFixStyleTag()
        => "<style id=\"" + AbyssDashboardFixStyleId + "\">" + AbyssDashboardFixCss + "</style>";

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
