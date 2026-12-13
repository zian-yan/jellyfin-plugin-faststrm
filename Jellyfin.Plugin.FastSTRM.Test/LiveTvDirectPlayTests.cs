using System;
using System.Collections.Generic;
using FastSTRM.Playback;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace FastSTRM.Test;

public class LiveTvDirectPlayTests
{
    private static MediaSourceInfo CreateLiveSource(
        string path = "http://iptv.example.com/live/channel1.ts",
        MediaProtocol protocol = MediaProtocol.Http,
        bool infiniteStream = true,
        string? container = null,
        bool requiresOpening = true,
        bool requiresClosing = true,
        bool requiresLooping = true,
        string? openToken = "LiveTvChannel_abc",
        bool supportsDirectPlay = false,
        bool isRemote = true,
        Dictionary<string, string>? headers = null)
        => new()
        {
            Path = path,
            Protocol = protocol,
            IsInfiniteStream = infiniteStream,
            Container = container,
            RequiresOpening = requiresOpening,
            RequiresClosing = requiresClosing,
            RequiresLooping = requiresLooping,
            OpenToken = openToken,
            SupportsDirectPlay = supportsDirectPlay,
            IsRemote = isRemote,
            RequiredHttpHeaders = headers
        };

    private static LiveTvDirectPlay.Settings CreateSettings(
        bool enabled = true,
        bool includeManifest = false,
        bool webCompat = true,
        string[]? blacklist = null)
        => new(enabled, includeManifest, webCompat, blacklist ?? Array.Empty<string>());

    [Fact]
    public void TryApply_RewritesSourceIntoDirectPlay()
    {
        var source = CreateLiveSource();

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Infuse");

        Assert.True(attempt.Applied);
        Assert.Equal(1, attempt.Count);
        Assert.Equal("direct", attempt.Reason);
        Assert.False(source.RequiresOpening);
        Assert.False(source.RequiresClosing);
        Assert.False(source.RequiresLooping);
        Assert.Null(source.OpenToken);
        Assert.True(source.SupportsDirectPlay);
    }

    [Fact]
    public void TryApply_PreservesPathRemoteFlagAndInfiniteStream()
    {
        var source = CreateLiveSource(path: "https://cdn.example.com/live/a.mkv", isRemote: true);

        _ = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Kodi");

        Assert.Equal("https://cdn.example.com/live/a.mkv", source.Path);
        Assert.True(source.IsRemote);
        Assert.True(source.IsInfiniteStream);
        Assert.Equal(MediaProtocol.Http, source.Protocol);
    }

    [Fact]
    public void TryApply_SkipsManifestPathByDefault()
    {
        var source = CreateLiveSource(path: "http://iptv.example.com/live/channel1.m3u8");

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipManifest, attempt.Reason);
        Assert.True(source.RequiresOpening);
        Assert.False(source.SupportsDirectPlay);
    }

    [Fact]
    public void TryApply_AppliesManifestWhenExplicitlyEnabled()
    {
        var source = CreateLiveSource(path: "http://iptv.example.com/live/channel1.m3u8?token=abc");

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(includeManifest: true), "Infuse");

        Assert.True(attempt.Applied);
        Assert.False(source.RequiresOpening);
        Assert.True(source.SupportsDirectPlay);
    }

    [Fact]
    public void TryApply_SkipsManifestContainerEvenWhenEnabled()
    {
        var source = CreateLiveSource(container: "hls");

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(includeManifest: true), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipManifestContainer, attempt.Reason);
        Assert.True(source.RequiresOpening);
    }

    [Fact]
    public void TryApply_SkipsLoopbackTargets()
    {
        var source = CreateLiveSource(path: "http://127.0.0.1:8080/live.ts");

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipLoopback, attempt.Reason);
        Assert.True(source.RequiresOpening);
    }

    [Fact]
    public void TryApply_SkipsNonHttpProtocols()
    {
        var source = CreateLiveSource(path: "udp://239.0.0.1:1234", protocol: MediaProtocol.Udp);

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipNonHttp, attempt.Reason);
    }

    [Fact]
    public void TryApply_SkipsFiniteSources()
    {
        var source = CreateLiveSource(infiniteStream: false);

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipNotInfinite, attempt.Reason);
    }

    [Fact]
    public void TryApply_SkipsBlacklistedClient()
    {
        var source = CreateLiveSource();
        var settings = CreateSettings(blacklist: new[] { "Infuse" });

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, settings, "Infuse Pro 7.8");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipBlacklisted, attempt.Reason);
        Assert.True(source.RequiresOpening);
    }

    [Fact]
    public void TryApply_BlacklistMatchesCaseInsensitively()
    {
        var source = CreateLiveSource();
        var settings = CreateSettings(blacklist: new[] { "jellyfin web" });

        var attempt = LiveTvDirectPlay.TryApply(
            new[] { source },
            settings,
            "Mozilla/5.0 (Windows NT 10.0) Jellyfin Web/10.10.0");

        Assert.False(attempt.Applied);
    }

    [Fact]
    public void TryApply_WebCompatOnlyTunesRemoteAndContainer()
    {
        var source = CreateLiveSource(path: "http://iptv.example.com/live/channel1.m3u8", isRemote: true);

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Jellyfin Web");

        Assert.True(attempt.Applied);
        Assert.Equal("web-compat", attempt.Reason);
        Assert.False(source.IsRemote);
        Assert.Equal("hls", source.Container);
        // 浏览器仍走服务端开流 + 转码，不能把直连开关掰开。
        Assert.True(source.RequiresOpening);
        Assert.False(source.SupportsDirectPlay);
        Assert.NotNull(source.OpenToken);
    }

    [Fact]
    public void TryApply_ReportsTunerHeadersForNativeClients()
    {
        var source = CreateLiveSource(headers: new Dictionary<string, string>
        {
            ["User-Agent"] = "Mozilla/5.0"
        });

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(), "Infuse");

        Assert.True(attempt.Applied);
        Assert.True(attempt.RequiredHeadersPresent);
    }

    [Fact]
    public void TryApply_ReturnsDisabledWhenSwitchIsOff()
    {
        var source = CreateLiveSource();

        var attempt = LiveTvDirectPlay.TryApply(new[] { source }, CreateSettings(enabled: false), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal(LiveTvDirectPlay.SkipDisabled, attempt.Reason);
        Assert.True(source.RequiresOpening);
    }

    [Fact]
    public void TryApply_OnlyRewritesEligibleSources()
    {
        var live = CreateLiveSource();
        var loopback = CreateLiveSource(path: "http://127.0.0.1/live.ts");

        var attempt = LiveTvDirectPlay.TryApply(new[] { loopback, live }, CreateSettings(), "Infuse");

        Assert.True(attempt.Applied);
        Assert.Equal(1, attempt.Count);
        Assert.True(loopback.RequiresOpening);
        Assert.False(live.RequiresOpening);
    }

    [Fact]
    public void TryApply_ReturnsNoSourceForEmptyList()
    {
        var attempt = LiveTvDirectPlay.TryApply(Array.Empty<MediaSourceInfo>(), CreateSettings(), "Infuse");

        Assert.False(attempt.Applied);
        Assert.Equal("no-source", attempt.Reason);
    }

    [Theory]
    [InlineData("Infuse, Kodi", 2)]
    [InlineData("Infuse;Kodi;VLC", 3)]
    [InlineData("  Infuse  \r\n Kodi ", 2)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    [InlineData(" , ; ", 0)]
    public void ParseBlacklist_SplitsOnCommasSemicolonsAndNewlines(string? value, int expected)
    {
        var entries = LiveTvDirectPlay.ParseBlacklist(value);

        Assert.Equal(expected, entries.Length);
    }

    [Fact]
    public void FromConfiguration_UsesEmptyDefaultsWhenConfigurationIsMissing()
    {
        var settings = LiveTvDirectPlay.FromConfiguration(null);

        Assert.False(settings.Enabled);
        Assert.Empty(settings.Blacklist);
    }

    [Theory]
    [InlineData("http://host/live/channel.m3u8", true)]
    [InlineData("http://host/live/channel.m3u8?token=a.b", true)]
    [InlineData("http://host/live/channel.mpd", true)]
    [InlineData("http://host/live/channel.ts", false)]
    [InlineData("http://host/live/channel", false)]
    [InlineData(null, false)]
    public void IsManifestPath_DetectsManifestExtensions(string? path, bool expected)
    {
        Assert.Equal(expected, LiveTvDirectPlay.IsManifestPath(path));
    }

    [Theory]
    [InlineData("hls", true)]
    [InlineData("ts,hls", true)]
    [InlineData("applehttp", true)]
    [InlineData("dash", true)]
    [InlineData("ts", false)]
    [InlineData("mp4,mkv", false)]
    [InlineData(null, false)]
    public void IsManifestContainer_DetectsManifestContainers(string? container, bool expected)
    {
        Assert.Equal(expected, LiveTvDirectPlay.IsManifestContainer(container));
    }
}
