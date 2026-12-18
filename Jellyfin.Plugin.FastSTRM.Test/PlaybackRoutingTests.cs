using System;
using System.Collections.Generic;
using System.IO;
using FastSTRM.Configuration;
using FastSTRM.Playback;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace FastSTRM.Test;

public class PlaybackRoutingTests
{
    private static Video CreateStrmItem(long? size, long? runTimeTicks, string? path = null)
        => new()
        {
            Path = path ?? Path.Combine(Path.GetTempPath(), "faststrm-routing", "movie.strm"),
            Size = size,
            RunTimeTicks = runTimeTicks
        };

    private static string CreateStrmFile(int length)
    {
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-routing", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, "movie.strm");
        File.WriteAllText(path, new string('a', length));
        return path;
    }

    private static string CreateStrmFileWithContent(string content)
    {
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-routing", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, "movie.strm");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void IsPlaybackReady_TrueWhenStreamInfoAndRemoteSizeArePresent()
    {
        var item = CreateStrmItem(
            size: 8L * 1024 * 1024,
            runTimeTicks: TimeSpan.FromMinutes(90).Ticks);

        Assert.True(MediaSourceInterceptor.IsPlaybackReady(item));
    }

    [Fact]
    public void IsPlaybackReady_FalseWhenRuntimeIsMissing()
    {
        var item = CreateStrmItem(size: 8L * 1024 * 1024, runTimeTicks: null);

        Assert.False(MediaSourceInterceptor.IsPlaybackReady(item));
    }

    [Fact]
    public void IsPlaybackReady_FalseWhenSizeIsMissing()
    {
        var item = CreateStrmItem(size: null, runTimeTicks: TimeSpan.FromMinutes(90).Ticks);

        Assert.False(MediaSourceInterceptor.IsPlaybackReady(item));
    }

    [Fact]
    public void IsPlaybackReady_FalseWhenSizeIsStillTheStrmFileLength()
    {
        var strmPath = CreateStrmFile(180);
        var item = CreateStrmItem(size: 180, runTimeTicks: TimeSpan.FromMinutes(90).Ticks, path: strmPath);

        Assert.True(RemoteSizeService.IsRemoteSizeMissing(item));
        Assert.False(MediaSourceInterceptor.IsPlaybackReady(item));
    }

    [Fact]
    public void IsPlaybackReady_TrueForResolvedShortClip()
    {
        var strmPath = CreateStrmFile(60);
        var item = CreateStrmItem(
            size: 300L * 1024,
            runTimeTicks: TimeSpan.FromSeconds(45).Ticks,
            path: strmPath);

        Assert.False(RemoteSizeService.IsRemoteSizeMissing(item));
        Assert.True(MediaSourceInterceptor.IsPlaybackReady(item));
    }

    [Fact]
    public void BuildProxyPath_ChecksTheLibraryAndManifestPolicyForEachVersion()
    {
        var primary = CreateStrmItem(null, null, CreateStrmFileWithContent("https://cdn.example/movie.mkv"));
        primary.Id = Guid.NewGuid();
        var alternate = CreateStrmItem(null, null, CreateStrmFileWithContent("https://cdn.example/alternate.mkv"));
        alternate.Id = Guid.NewGuid();
        var manifest = CreateStrmItem(null, null, Path.Combine(Path.GetDirectoryName(primary.Path!)!, "live.strm"));
        manifest.Id = Guid.NewGuid();
        File.WriteAllText(manifest.Path!, "https://cdn.example/live.m3u8");
        var request = new DefaultHttpContext().Request;
        request.Scheme = "https";
        request.Host = new HostString("jellyfin.example");
        var config = new PluginConfiguration
        {
            EnableStrmDirectRedirect = true,
            StrmDirectRedirectProxy = true,
            StrmDirectRedirectLibraryPrefixes = Path.GetDirectoryName(primary.Path!)!,
            StrmDirectRedirectIncludeManifest = false
        };
        var settings = StrmDirectRedirect.FromConfiguration(config);

        string? Build(Video version, StrmDirectRedirect.Settings policy) => MediaSourceInterceptor.BuildProxyPath(
            request, primary, version, new MediaSourceInfo { Id = version.Id.ToString("N") }, policy);

        Assert.Contains("faststrm_proxy=1", Assert.IsType<string>(Build(primary, settings)));
        Assert.Null(Build(alternate, settings));
        Assert.Null(Build(manifest, settings));
        config.StrmDirectRedirectIncludeManifest = true;
        Assert.Contains("mediaSourceId=" + manifest.Id.ToString("N"),
            Assert.IsType<string>(Build(manifest, StrmDirectRedirect.FromConfiguration(config))));
    }

    [Fact]
    public void ForceDirectPlay_ClearsTheTranscodingOptions()
    {
        var source = new MediaSourceInfo
        {
            SupportsDirectPlay = false,
            SupportsTranscoding = true,
            TranscodingUrl = "/videos/1/master.m3u8",
            TranscodingContainer = "ts"
        };

        Assert.True(MediaSourceInterceptor.ForceDirectPlay(new[] { source }));

        Assert.True(source.SupportsDirectPlay);
        Assert.False(source.SupportsTranscoding);
        Assert.Null(source.TranscodingUrl);
        Assert.Null(source.TranscodingContainer);
    }

    [Fact]
    public void ForceDirectPlay_ReportsNoChangeWhenTheSourceIsAlreadyDirectPlayOnly()
    {
        var source = new MediaSourceInfo
        {
            SupportsDirectPlay = true,
            SupportsTranscoding = false
        };

        Assert.False(MediaSourceInterceptor.ForceDirectPlay(new[] { source }));
    }

    [Fact]
    public void ApplyShortcutTarget_UsesTheFreshSignedUrlFromTheStrmFile()
    {
        var url = "http://192.168.10.228:5244/d/media/movie.mkv?sign=abc=:0";
        var strmPath = CreateStrmFileWithContent(url + "\n");
        var item = CreateStrmItem(size: 296, runTimeTicks: null, path: strmPath);
        var sources = new List<MediaSourceInfo>
        {
            new()
            {
                Path = "/data/op_strm/movie.mkv.strm",
                Protocol = MediaProtocol.File,
                Container = "strm"
            }
        };

        MediaSourceInterceptor.ApplyShortcutTarget(item, sources);

        Assert.Equal(url, sources[0].Path);
        Assert.Equal(MediaProtocol.Http, sources[0].Protocol);
        Assert.True(sources[0].IsRemote);
        Assert.Equal("mkv", sources[0].Container);
    }

    [Fact]
    public void ApplyShortcutTarget_LeavesSourcesAloneWhenTheStrmFileHasNoRemoteUrl()
    {
        var strmPath = CreateStrmFileWithContent("/local/path/movie.mkv\n");
        var item = CreateStrmItem(size: 296, runTimeTicks: null, path: strmPath);
        var sources = new List<MediaSourceInfo>
        {
            new()
            {
                Path = "/data/op_strm/movie.mkv.strm",
                Protocol = MediaProtocol.File,
                Container = "strm"
            }
        };

        MediaSourceInterceptor.ApplyShortcutTarget(item, sources);

        Assert.Equal("/data/op_strm/movie.mkv.strm", sources[0].Path);
        Assert.Equal(MediaProtocol.File, sources[0].Protocol);
        Assert.Equal("strm", sources[0].Container);
    }

    [Fact]
    public void ApplyShortcutTarget_UsesEachVersionsOwnStrmUrl()
    {
        const string primaryUrl = "http://93.184.216.34/primary.mkv";
        const string alternateUrl = "http://93.184.216.34/alternate.mkv";
        var primaryId = Guid.NewGuid();
        var alternateId = Guid.NewGuid();
        var primary = new Video
        {
            Id = primaryId,
            Path = CreateStrmFileWithContent(primaryUrl + "\n"),
            Size = 296
        };
        var alternate = new Video
        {
            Id = alternateId,
            Path = CreateStrmFileWithContent(alternateUrl + "\n"),
            Size = 296
        };
        var sources = new List<MediaSourceInfo>
        {
            new()
            {
                Id = primaryId.ToString("N"),
                Path = "/data/op_strm/primary.mkv.strm",
                Protocol = MediaProtocol.File
            },
            new()
            {
                Id = alternateId.ToString("N"),
                Path = "/data/op_strm/alternate.mkv.strm",
                Protocol = MediaProtocol.File
            }
        };

        MediaSourceInterceptor.ApplyShortcutTarget(
            primary,
            sources,
            id => id == alternateId ? alternate : null);

        Assert.Equal(primaryUrl, sources[0].Path);
        Assert.Equal(alternateUrl, sources[1].Path);
        Assert.Equal("mkv", sources[0].Container);
        Assert.Equal("mkv", sources[1].Container);
    }

    [Fact]
    public void ApplyShortcutTarget_DoesNotReuseThePrimaryUrlForAnUnknownVersion()
    {
        var primary = new Video
        {
            Id = Guid.NewGuid(),
            Path = CreateStrmFileWithContent("http://93.184.216.34/primary.mkv\n"),
            Size = 296
        };
        var sources = new List<MediaSourceInfo>
        {
            new()
            {
                Id = Guid.NewGuid().ToString("N"),
                Path = "/data/op_strm/unknown.mkv.strm",
                Protocol = MediaProtocol.File
            }
        };

        MediaSourceInterceptor.ApplyShortcutTarget(primary, sources, _ => null);

        Assert.Equal("/data/op_strm/unknown.mkv.strm", sources[0].Path);
        Assert.Equal(MediaProtocol.File, sources[0].Protocol);
    }
}
