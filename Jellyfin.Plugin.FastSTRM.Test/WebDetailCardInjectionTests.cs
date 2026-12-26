using System;
using FastSTRM.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace FastSTRM.Test;

public class WebDetailCardInjectionTests
{
    [Theory]
    [InlineData("/web/index.html", "")]
    [InlineData("/web/", "")]
    [InlineData("/web", "")]
    [InlineData("/jellyfin/web/index.html", "/jellyfin")]
    [InlineData("/Jellyfin/Web/index.html", "/Jellyfin")]
    [InlineData("/nested/base/web/", "/nested/base")]
    public void TryGetWebBasePath_RecognizesWebShell(string path, string expected)
    {
        Assert.True(WebDetailCardHtmlInjector.TryGetWebBasePath(path, out var basePath));
        Assert.Equal(expected, basePath);
    }

    [Theory]
    [InlineData("/web/app.js")]
    [InlineData("/index.html")]
    [InlineData("/web/index.htm")]
    [InlineData("/web/foo/bar")]
    [InlineData("/someweb")]
    [InlineData("")]
    [InlineData(null)]
    public void TryGetWebBasePath_RejectsOtherPaths(string? path)
    {
        Assert.False(WebDetailCardHtmlInjector.TryGetWebBasePath(path, out var basePath));
        Assert.Equal(string.Empty, basePath);
    }

    [Fact]
    public void BuildScriptTag_UsesBasePathAndVersion()
    {
        var tag = WebDetailCardHtmlInjector.BuildScriptTag("/jellyfin", "3.8.10.0");

        Assert.Contains("id=\"faststrm-web-card\"", tag, StringComparison.Ordinal);
        Assert.Contains(
            "src=\"/jellyfin/FastStrm/Web/introOutroCard.js?v=3.8.10.0\"",
            tag,
            StringComparison.Ordinal);
        Assert.Contains("data-faststrm-base=\"/jellyfin\"", tag, StringComparison.Ordinal);
        Assert.EndsWith("defer></script>", tag, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildScriptTag_HandlesRootBaseAndMissingVersion()
    {
        var tag = WebDetailCardHtmlInjector.BuildScriptTag("/", null);

        Assert.Contains("src=\"/FastStrm/Web/introOutroCard.js\"", tag, StringComparison.Ordinal);
        Assert.Contains("data-faststrm-base=\"\"", tag, StringComparison.Ordinal);
    }

    [Fact]
    public void InjectScript_AddsScriptBeforeBodyEndAndIsIdempotent()
    {
        const string html = "<html><body><div id=\"app\"></div></body></html>";
        const string tag = "<script id=\"faststrm-web-card\" src=\"/FastStrm/Web/introOutroCard.js\" defer></script>";

        var injected = WebDetailCardHtmlInjector.InjectScript(
            html,
            tag,
            WebDetailCardHtmlInjector.CardScriptId);

        Assert.Contains(tag, injected, StringComparison.Ordinal);
        Assert.True(
            injected.IndexOf(tag, StringComparison.Ordinal)
            < injected.IndexOf("</body>", StringComparison.Ordinal));
        Assert.Equal(
            injected,
            WebDetailCardHtmlInjector.InjectScript(
                injected,
                tag,
                WebDetailCardHtmlInjector.CardScriptId));
    }

    [Fact]
    public void InjectScript_FallsBackToHtmlEndAndDocumentEnd()
    {
        const string tag = "<script id=\"faststrm-web-card\" src=\"/FastStrm/Web/introOutroCard.js\" defer></script>";

        var intoHtml = WebDetailCardHtmlInjector.InjectScript(
            "<html><head></head></html>",
            tag,
            WebDetailCardHtmlInjector.CardScriptId);
        Assert.Contains(tag, intoHtml, StringComparison.Ordinal);
        Assert.True(
            intoHtml.IndexOf(tag, StringComparison.Ordinal)
            < intoHtml.IndexOf("</html>", StringComparison.Ordinal));

        var appended = WebDetailCardHtmlInjector.InjectScript(
            "<div>root</div>",
            tag,
            WebDetailCardHtmlInjector.CardScriptId);
        Assert.EndsWith(tag + Environment.NewLine, appended, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildExternalPlayersScriptTag_UsesBasePathAndVersion()
    {
        var tag = WebDetailCardHtmlInjector.BuildExternalPlayersScriptTag("/jellyfin", "3.8.10.0");

        Assert.Contains("id=\"faststrm-web-external-players\"", tag, StringComparison.Ordinal);
        Assert.Contains(
            "src=\"/jellyfin/FastStrm/Web/embyLaunchPotplayer.js?v=3.8.10.0\"",
            tag,
            StringComparison.Ordinal);
        Assert.Contains("data-faststrm-base=\"/jellyfin\"", tag, StringComparison.Ordinal);
        Assert.EndsWith("defer></script>", tag, StringComparison.Ordinal);
    }

    [Fact]
    public void InjectScript_InjectsBothScriptsAndIsIdempotent()
    {
        const string html = "<html><body><div id=\"app\"></div></body></html>";
        var cardTag = WebDetailCardHtmlInjector.BuildScriptTag("/", "3.8.10.0");
        var externalTag = WebDetailCardHtmlInjector.BuildExternalPlayersScriptTag("/", "3.8.10.0");

        var injected = WebDetailCardHtmlInjector.InjectScript(
            html,
            cardTag,
            WebDetailCardHtmlInjector.CardScriptId);
        injected = WebDetailCardHtmlInjector.InjectScript(
            injected,
            externalTag,
            WebDetailCardHtmlInjector.ExternalPlayersScriptId);

        Assert.Contains(cardTag, injected, StringComparison.Ordinal);
        Assert.Contains(externalTag, injected, StringComparison.Ordinal);
        Assert.True(
            injected.IndexOf(cardTag, StringComparison.Ordinal)
            < injected.IndexOf("</body>", StringComparison.Ordinal));
        Assert.True(
            injected.IndexOf(externalTag, StringComparison.Ordinal)
            < injected.IndexOf("</body>", StringComparison.Ordinal));
        Assert.Equal(
            injected,
            WebDetailCardHtmlInjector.InjectScript(
                injected,
                externalTag,
                WebDetailCardHtmlInjector.ExternalPlayersScriptId));
    }

    [Fact]
    public void EmbeddedCardScript_IsAvailable()
    {
        var script = WebDetailCardAssets.ScriptContent;

        Assert.Contains("FastStrm/Web/segments/", script, StringComparison.Ordinal);
        Assert.Contains("faststrm-web-detail-card", script, StringComparison.Ordinal);
        Assert.Contains("is-abyss", script, StringComparison.Ordinal);
        Assert.Contains("--abyss-accent", script, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedExternalPlayersScript_IsJellyfinOnly()
    {
        var script = WebDetailCardAssets.ExternalPlayersScriptContent;

        Assert.Contains("ExternalPlayersBtns", script, StringComparison.Ordinal);
        Assert.Contains("viewbeforeshow", script, StringComparison.Ordinal);
        Assert.Contains("select.selectSubtitles", script, StringComparison.Ordinal);
        Assert.Contains("embyPot", script, StringComparison.Ordinal);
        Assert.DoesNotContain("isEmby", script, StringComparison.Ordinal);
        Assert.DoesNotContain("/emby/videos", script, StringComparison.Ordinal);
        Assert.DoesNotContain("embyMainDetailButtons", script, StringComparison.Ordinal);
        Assert.DoesNotContain("GM_", script, StringComparison.Ordinal);
        Assert.Contains("fsrm-abyss", script, StringComparison.Ordinal);
        Assert.Contains("fsrm-etlp-active", script, StringComparison.Ordinal);
        Assert.DoesNotContain("classList.toggle(\"button-submit\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedScripts_WaitForRenderedDetailContent()
    {
        Assert.Contains("isDetailContentReady", WebDetailCardAssets.ScriptContent, StringComparison.Ordinal);
        Assert.Contains("nameContainer", WebDetailCardAssets.ExternalPlayersScriptContent, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSeriesProbeScriptTag_UsesBasePathAndVersion()
    {
        var tag = WebDetailCardHtmlInjector.BuildSeriesProbeScriptTag("/jellyfin", "3.8.10.0");

        Assert.Contains("id=\"faststrm-web-series-probe\"", tag, StringComparison.Ordinal);
        Assert.Contains(
            "src=\"/jellyfin/FastStrm/Web/seriesProbeCard.js?v=3.8.10.0\"",
            tag,
            StringComparison.Ordinal);
        Assert.Contains("data-faststrm-base=\"/jellyfin\"", tag, StringComparison.Ordinal);
        Assert.EndsWith("defer></script>", tag, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedSeriesProbeScript_IsAdministratorOnly()
    {
        var script = WebDetailCardAssets.SeriesProbeScriptContent;

        Assert.Contains("FastStrm/SeriesProbe/Status", script, StringComparison.Ordinal);
        Assert.Contains("FastStrm/SeriesProbe/Start", script, StringComparison.Ordinal);
        Assert.Contains("IsAdministrator", script, StringComparison.Ordinal);
        Assert.Contains("faststrm-series-probe-card", script, StringComparison.Ordinal);
        Assert.Contains("探测", script, StringComparison.Ordinal);
        Assert.DoesNotContain(".accessToken(", script, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Emby-Token", script, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedSeriesProbeScript_SupportsAbyssTheme()
    {
        var script = WebDetailCardAssets.SeriesProbeScriptContent;

        Assert.Contains("hasAbyssTheme", script, StringComparison.Ordinal);
        Assert.Contains("applyCardTheme", script, StringComparison.Ordinal);
        Assert.Contains("is-abyss", script, StringComparison.Ordinal);
        Assert.Contains("--abyss-accent", script, StringComparison.Ordinal);
        Assert.Contains("--abyss-glass-tint", script, StringComparison.Ordinal);
        Assert.Contains("--abyss-glass-blur", script, StringComparison.Ordinal);
        Assert.Contains("--abyss-radius", script, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedSeriesProbeScript_SupportsMovieDetails()
    {
        var script = WebDetailCardAssets.SeriesProbeScriptContent;

        Assert.Contains("ItemKind", script, StringComparison.Ordinal);
        Assert.Contains("movieStrings", script, StringComparison.Ordinal);
        Assert.Contains("Movie probe", script, StringComparison.Ordinal);
        Assert.Contains("单片探测", script, StringComparison.Ordinal);
    }
}
