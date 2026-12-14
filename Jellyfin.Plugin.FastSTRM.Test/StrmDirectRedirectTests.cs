using System;
using System.IO;
using FastSTRM.Common;
using FastSTRM.Configuration;
using FastSTRM.Playback;
using MediaBrowser.Controller.Entities;
using Xunit;

namespace FastSTRM.Test;

public class StrmDirectRedirectTests
{
    private const string RemoteUrl = "http://93.184.216.34/d/media/movie.mkv";

    [Fact]
    public void TryBuild_RedirectsStaticStrmVideoAndKeepsTheSignedQuery()
    {
        const string signed = "http://93.184.216.34/d/media/movie.mkv?sign=abc%2Bdef%3D%3A0";
        using var strm = new TempStrm(signed + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out var location,
            out var reason);

        Assert.True(applied);
        Assert.Equal(StrmDirectRedirect.Applied, reason);
        Assert.Equal(signed, location);
    }

    [Fact]
    public void ResolvePlaybackItem_UsesTheAlternateVersionForTheMediaSourceId()
    {
        var primary = new Video { Id = Guid.NewGuid(), Path = "/media/primary.strm" };
        var alternate = new Video { Id = Guid.NewGuid(), Path = "/media/alternate.strm" };

        var resolved = StrmDirectRedirect.ResolvePlaybackItem(
            primary,
            alternate.Id.ToString("N"),
            id => id == alternate.Id ? alternate : null);

        Assert.Same(alternate, resolved);
    }

    [Fact]
    public void ResolvePlaybackItem_KeepsThePrimaryForThePrimaryOrAnUnknownMediaSourceId()
    {
        var primary = new Video { Id = Guid.NewGuid(), Path = "/media/primary.strm" };

        Assert.Same(
            primary,
            StrmDirectRedirect.ResolvePlaybackItem(primary, primary.Id.ToString("N"), _ => null));
        Assert.Same(
            primary,
            StrmDirectRedirect.ResolvePlaybackItem(primary, Guid.NewGuid().ToString("N"), _ => null));
        Assert.Same(primary, StrmDirectRedirect.ResolvePlaybackItem(primary, null, _ => null));
    }

    [Fact]
    public void TryBuild_RedirectsToTheRequestedAlternateVersionsUrl()
    {
        const string primaryUrl = "http://93.184.216.34/primary.mkv";
        const string alternateUrl = "http://93.184.216.34/alternate.mkv";
        using var primaryStrm = new TempStrm(primaryUrl + "\n");
        using var alternateStrm = new TempStrm(alternateUrl + "\n");
        var primary = new Video { Id = Guid.NewGuid(), Path = primaryStrm.FilePath };
        var alternate = new Video { Id = Guid.NewGuid(), Path = alternateStrm.FilePath };
        var item = StrmDirectRedirect.ResolvePlaybackItem(
            primary,
            alternate.Id.ToString("N"),
            id => id == alternate.Id ? alternate : null);

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out var location,
            out var reason);

        Assert.True(applied);
        Assert.Equal(StrmDirectRedirect.Applied, reason);
        Assert.Equal(alternateUrl, location);
    }

    [Fact]
    public void TryBuild_RedirectsNonStaticRequestsByDefault()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: false,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out var location,
            out var reason);

        Assert.True(applied);
        Assert.Equal(StrmDirectRedirect.Applied, reason);
        Assert.Equal(RemoteUrl, location);
    }

    [Fact]
    public void TryBuild_LeavesNonStaticRequestsAloneWhenRequireStaticIsOn()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: false,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(requireStatic: true),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipNotStatic, reason);
    }

    [Fact]
    public void TryBuild_LeavesBlacklistedClientsAlone()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Jellyfin Web",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipBlacklisted, reason);
    }

    [Fact]
    public void TryBuild_RejectsNonStrmItems()
    {
        var item = new Video { Path = "/media/movie.mkv" };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipNotStrm, reason);
    }

    [Fact]
    public void TryBuild_RejectsAudioWhenAudioRedirectIsDisabled()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: true,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(includeAudio: false),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipAudioDisabled, reason);
    }

    [Fact]
    public void TryBuild_RejectsLiveStreamRequests()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: true,
            requestHost: "jellyfin:8096",
            Settings(),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipLiveStream, reason);
    }

    [Fact]
    public void TryBuild_AppliesTheClientUrlRewriteAndKeepsTheQuery()
    {
        using var strm = new TempStrm("http://alist:5244/d/media/movie.mkv?sign=a%2Bb\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(
                rewrites: new[]
                {
                    new StrmDirectRedirect.UrlRewrite("http://alist:5244", "https://alist.example.com")
                }),
            out var location,
            out var reason);

        Assert.True(applied);
        Assert.Equal(StrmDirectRedirect.Applied, reason);
        Assert.Equal("https://alist.example.com/d/media/movie.mkv?sign=a%2Bb", location);
    }

    [Fact]
    public void TryBuild_RejectsItemsOutsideTheConfiguredLibraryPrefixes()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(prefixes: new[] { "/media/cloud" }),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipLibraryPrefix, reason);
    }

    [Fact]
    public void TryBuild_AcceptsItemsInsideTheConfiguredLibraryPrefixes()
    {
        using var strm = new TempStrm(RemoteUrl + "\n");
        var item = new Video { Path = strm.FilePath };
        var directory = Path.GetDirectoryName(strm.FilePath)!;

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(prefixes: new[] { directory }),
            out _,
            out var reason);

        Assert.True(applied);
        Assert.Equal(StrmDirectRedirect.Applied, reason);
    }

    [Fact]
    public void TryBuild_RejectsManifestUrlsUnlessExplicitlyEnabled()
    {
        using var strm = new TempStrm("http://93.184.216.34/live/playlist.m3u8\n");
        var item = new Video { Path = strm.FilePath };

        var skipped = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out _,
            out var reason);
        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(includeManifest: true),
            out var location,
            out _);

        Assert.False(skipped);
        Assert.Equal(StrmDirectRedirect.SkipManifest, reason);
        Assert.True(applied);
        Assert.Equal("http://93.184.216.34/live/playlist.m3u8", location);
    }

    [Fact]
    public void TryBuild_RejectsSelfReferentialUrls()
    {
        using var strm = new TempStrm("http://jellyfin:8096/FastStrm/Redirect?item=1\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipSelfTarget, reason);
    }

    [Fact]
    public void TryBuild_RejectsControlCharactersInTheStrmUrl()
    {
        using var strm = new TempStrm("http://93.184.216.34/movie.mkv\u0001broken\n");
        var item = new Video { Path = strm.FilePath };

        var applied = StrmDirectRedirect.TryBuild(
            item,
            "Infuse",
            isAudio: false,
            isStatic: true,
            hasLiveStreamId: false,
            requestHost: "jellyfin:8096",
            Settings(),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipInvalidUrl, reason);
    }

    [Fact]
    public void TryNormalizeUrl_KeepsPercentEncodingAndEscapesIriCharacters()
    {
        var ok = StrmDirectRedirect.TryNormalizeUrl(
            "http://93.184.216.34/电影 1.mkv?sign=a%2Bb",
            out var normalized);

        Assert.True(ok);
        Assert.Contains("%E7%94%B5%E5%BD%B1%201.mkv", normalized);
        Assert.Contains("sign=a%2Bb", normalized);
        Assert.DoesNotContain("+", normalized);
    }

    [Fact]
    public void TryNormalizeUrl_RejectsNonHttpSchemes()
    {
        Assert.False(StrmDirectRedirect.TryNormalizeUrl("ftp://93.184.216.34/movie.mkv", out _));
        Assert.False(StrmDirectRedirect.TryNormalizeUrl("/media/movie.mkv", out _));
    }

    [Fact]
    public void TryNormalizeUrl_RejectsAnOverlongUrl()
    {
        var url = "http://93.184.216.34/" + new string('a', StrmItem.MaxRemoteUrlLength);

        Assert.False(StrmDirectRedirect.TryNormalizeUrl(url, out var normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void TryGetPublishTarget_KeepsTheSignedQueryAndAppliesRewriteRules()
    {
        var settings = Settings(rewrites: new[]
        {
            new StrmDirectRedirect.UrlRewrite("http://alist:5244", "https://alist.example.com")
        });

        var applied = StrmDirectRedirect.TryGetPublishTarget(
            "http://alist:5244/d/115/movie.mkv?sign=abc%2Bdef%3D%3A0",
            "jellyfin:8096",
            settings,
            out var url,
            out var reason);

        Assert.True(applied);
        Assert.Equal(StrmDirectRedirect.Applied, reason);
        Assert.Equal("https://alist.example.com/d/115/movie.mkv?sign=abc%2Bdef%3D%3A0", url);
    }

    [Fact]
    public void TryGetPublishTarget_RejectsASelfTarget()
    {
        var applied = StrmDirectRedirect.TryGetPublishTarget(
            "http://jellyfin:8096/Videos/1/stream?static=true",
            "jellyfin:8096",
            Settings(),
            out var url,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipSelfTarget, reason);
        Assert.Equal(string.Empty, url);
    }

    [Fact]
    public void TryGetPublishTarget_RejectsAnInvalidUrl()
    {
        var applied = StrmDirectRedirect.TryGetPublishTarget(
            "ftp://93.184.216.34/movie.mkv",
            null,
            Settings(),
            out _,
            out var reason);

        Assert.False(applied);
        Assert.Equal(StrmDirectRedirect.SkipInvalidUrl, reason);
    }

    [Fact]
    public void PublishResolvedUrl_IsOffByDefault()
        => Assert.False(new PluginConfiguration().StrmDirectRedirectPublishResolvedUrl);

    [Fact]
    public void ProxyMode_IsOffByDefault()
        => Assert.False(new PluginConfiguration().StrmDirectRedirectProxy);

    [Fact]
    public void FromConfiguration_MapsProxyMode()
    {
        Assert.True(StrmDirectRedirect.FromConfiguration(
            new PluginConfiguration { StrmDirectRedirectProxy = true }).Proxy);
        Assert.False(StrmDirectRedirect.FromConfiguration(new PluginConfiguration()).Proxy);
    }

    [Fact]
    public void RequireStatic_IsOffByDefault()
        => Assert.False(new PluginConfiguration().StrmDirectRedirectRequireStatic);

    [Theory]
    [InlineData("/Videos/abc/original", true)]
    [InlineData("/Videos/abc/original.mkv", true)]
    [InlineData("/Videos/abc/stream", false)]
    [InlineData("/Videos/abc/stream.mkv", false)]
    [InlineData("/Videos/abc/Subtitles/2/Stream.ass", false)]
    public void IsOriginalRoute_MatchesOnlyTheOriginalRoute(string path, bool expected)
        => Assert.Equal(expected, StrmDirectRedirectFilter.IsOriginalRoute(new Microsoft.AspNetCore.Http.PathString(path)));

    [Fact]
    public void FromConfiguration_MapsRequireStatic()
    {
        Assert.True(StrmDirectRedirect.FromConfiguration(
            new PluginConfiguration { StrmDirectRedirectRequireStatic = true }).RequireStatic);
        Assert.False(StrmDirectRedirect.FromConfiguration(new PluginConfiguration()).RequireStatic);
    }

    [Theory]
    [InlineData("GET", false, null)]
    [InlineData("HEAD", false, StrmDirectRedirectFilter.HeadPassthrough)]
    [InlineData("HEAD", true, null)]
    [InlineData("POST", false, "not-get")]
    public void GetMethodSkipReason_RedirectsOnlyGetUnlessTheRequestWasRoutedHere(string method, bool forced, string? expected)
        => Assert.Equal(expected, StrmDirectRedirectFilter.GetMethodSkipReason(method, forced));

    [Fact]
    public void RedirectTimeout_DefaultsToTenSeconds()
    {
        Assert.Equal(10, PluginConfiguration.DefaultStrmDirectRedirectTimeoutSeconds);
        Assert.Equal(10, new PluginConfiguration().GetStrmDirectRedirectTimeoutSeconds());
    }

    private static StrmDirectRedirect.Settings Settings(
        bool includeAudio = true,
        bool includeManifest = false,
        bool requireRange = false,
        string blacklist = "Jellyfin Web",
        string[]? prefixes = null,
        StrmDirectRedirect.UrlRewrite[]? rewrites = null,
        bool requireStatic = false)
        => new(
            Enabled: true,
            IncludeAudio: includeAudio,
            IncludeManifest: includeManifest,
            Follow302: true,
            TimeoutSeconds: 3,
            RequireRange: requireRange,
            ClientBlacklist: LiveTvDirectPlay.ParseBlacklist(blacklist),
            LibraryPrefixes: prefixes ?? Array.Empty<string>(),
            UrlRewrites: rewrites ?? Array.Empty<StrmDirectRedirect.UrlRewrite>(),
            RequireStatic: requireStatic);

    private sealed class TempStrm : IDisposable
    {
        private readonly string _directory;

        public TempStrm(string content)
        {
            _directory = Path.Combine(Path.GetTempPath(), "faststrm-302", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            FilePath = Path.Combine(_directory, "movie.strm");
            File.WriteAllText(FilePath, content);
        }

        public string FilePath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }
}
