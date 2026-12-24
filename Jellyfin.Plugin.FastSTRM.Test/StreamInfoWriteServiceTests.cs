using System;
using System.Collections.Generic;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace FastSTRM.Test;

public class StreamInfoWriteServiceTests
{
    private static Episode CreateScrapedEpisode()
        => new()
        {
            Path = "/media/show/疾风劲草.S01E01.strm",
            Name = "疾风劲草",
            ForcedSortName = "疾风劲草",
            OriginalTitle = "疾风劲草",
            Overview = "国安反谍剧",
            OfficialRating = "PG-13",
            CustomRating = "custom",
            Tagline = "tagline",
            HomePageUrl = "https://example.invalid/show",
            OriginalLanguage = "zh",
            Genres = new[] { "悬疑", "剧情" },
            Studios = new[] { "CCTV-8" },
            Tags = new[] { "国产剧" },
            ProductionLocations = new[] { "CN" },
            ProductionYear = 2026,
            PremiereDate = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            IndexNumber = 1,
            ParentIndexNumber = 1,
            CommunityRating = 8.1f,
            CriticRating = 7.2f,
            PreferredMetadataCountryCode = "CN",
            PreferredMetadataLanguage = "zh-CN",
            SubtitleFiles = new[] { "/media/疾风劲草.S01E01.zh.ass" },
            AudioFiles = new[] { "/media/疾风劲草.S01E01.zh.mka" },
            ProviderIds = new Dictionary<string, string> { { "Tmdb", "300451" } }
        };

    [Fact]
    public void ApplyStreamFields_LeavesEveryScrapedFieldAlone()
    {
        var item = CreateScrapedEpisode();
        var before = ProbeMetadataSnapshot.Capture(item);

        var streams = new List<MediaStream>
        {
            new() { Index = 0, Type = MediaStreamType.Video, Codec = "hevc", Width = 3840, Height = 2160 },
            new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac" }
        };
        var mediaInfo = new MediaInfo
        {
            RunTimeTicks = TimeSpan.FromMinutes(42).Ticks,
            Bitrate = 12_345_678,
            Container = "mkv",
            Timestamp = TransportStreamTimestamp.Valid,
            Video3DFormat = Video3DFormat.FullSideBySide,
            // Deliberately conflicting embedded metadata. The writer must never read these.
            Name = "embedded title",
            Overview = "embedded overview",
            Genres = new[] { "Action" },
            ProductionYear = 1999,
            ProviderIds = new Dictionary<string, string> { { "Tmdb", "999" } },
            MediaStreams = streams
        };

        StreamInfoWriteService.ApplyStreamFields(item, mediaInfo, streams, hasSubtitles: true);

        Assert.False(before.Restore(item));
        Assert.Equal("疾风劲草", item.Name);
        Assert.Equal("国安反谍剧", item.Overview);
        Assert.Equal(new[] { "悬疑", "剧情" }, item.Genres);
        Assert.Equal(2026, item.ProductionYear);
        Assert.Equal("300451", item.ProviderIds["Tmdb"]);

        Assert.Equal(TimeSpan.FromMinutes(42).Ticks, item.RunTimeTicks);
        Assert.Equal(12_345_678, item.TotalBitrate);
        Assert.Equal("mkv", item.Container);
        Assert.Equal(3840, item.Width);
        Assert.Equal(2160, item.Height);
        Assert.Equal(0, item.DefaultVideoStreamIndex);
        Assert.True(item.HasSubtitles);
        Assert.Equal(Video3DFormat.FullSideBySide, item.Video3DFormat);
        Assert.Equal(TransportStreamTimestamp.Valid, item.Timestamp);
    }

    [Fact]
    public void ApplyStreamFields_DoesNotOverwriteAnExistingVideo3DFormat()
    {
        var item = CreateScrapedEpisode();
        item.Video3DFormat = Video3DFormat.HalfSideBySide;
        var streams = new List<MediaStream> { new() { Index = 0, Type = MediaStreamType.Video } };
        var mediaInfo = new MediaInfo { Video3DFormat = Video3DFormat.MVC, MediaStreams = streams };

        StreamInfoWriteService.ApplyStreamFields(item, mediaInfo, streams, hasSubtitles: false);

        Assert.Equal(Video3DFormat.HalfSideBySide, item.Video3DFormat);
    }

    [Fact]
    public void CreateRequest_UsesTheStrmTargetAsTheMediaSourcePath()
    {
        var item = new Episode { Path = "/media/show/episode.strm", VideoType = VideoType.VideoFile };

        var request = StreamInfoWriteService.CreateRequest(item, "https://example.invalid/remote.mkv");

        Assert.True(request.ExtractChapters);
        Assert.Equal(DlnaProfileType.Video, request.MediaType);
        Assert.Equal("https://example.invalid/remote.mkv", request.MediaSource.Path);
        Assert.Equal(MediaProtocol.Http, request.MediaSource.Protocol);
        Assert.Equal(VideoType.VideoFile, request.MediaSource.VideoType);
    }
}
