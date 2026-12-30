using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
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

    [Fact]
    public async Task TryWriteAsync_ReloadsLatestScrapedInstanceAndUsesMetadataImport()
    {
        var path = WriteStrm("http://example.invalid/remote.mkv\n");
        try
        {
            var id = Guid.NewGuid();
            var staleItem = new Episode
            {
                Id = id,
                Path = path,
                Name = "raw.filename.S01E01",
                Size = new FileInfo(path).Length,
                DateLastRefreshed = DateTime.MinValue
            };
            var scrapedItem = CreateScrapedEpisode();
            scrapedItem.Id = id;
            scrapedItem.Path = path;
            scrapedItem.Size = staleItem.Size;
            scrapedItem.DateLastRefreshed = DateTime.UtcNow;

            var harness = new WriteServiceHarness(
                staleItem,
                onProbe: library => library.CurrentItem = scrapedItem);

            var wrote = await harness.Service.TryWriteAsync(staleItem, CancellationToken.None);

            Assert.True(wrote);
            var update = Assert.Single(harness.Library.Updates);
            Assert.Same(scrapedItem, update.Item);
            Assert.Equal(ItemUpdateType.MetadataImport, update.Reason);
            Assert.Equal("疾风劲草", scrapedItem.Name);
            Assert.Equal("国安反谍剧", scrapedItem.Overview);
            Assert.Equal("300451", scrapedItem.ProviderIds["Tmdb"]);
            Assert.Equal(TimeSpan.FromMinutes(42).Ticks, scrapedItem.RunTimeTicks);
            Assert.Equal("mkv", scrapedItem.Container);
            Assert.Equal(3840, scrapedItem.Width);
            Assert.Equal(2160, scrapedItem.Height);
            Assert.Null(staleItem.RunTimeTicks);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TryWriteAsync_WithRemoteSize_PersistsStreamInfoAndSizeInSingleUpdate()
    {
        const long remoteSize = 8L * 1024 * 1024;
        var path = WriteStrm("http://example.invalid/remote.mkv\n");
        try
        {
            var item = CreateScrapedEpisode();
            item.Id = Guid.NewGuid();
            item.Path = path;
            item.Size = new FileInfo(path).Length;
            item.DateLastRefreshed = DateTime.UtcNow;

            var harness = new WriteServiceHarness(item);

            var wrote = await harness.Service.TryWriteAsync(item, remoteSize, CancellationToken.None);

            Assert.True(wrote);
            var update = Assert.Single(harness.Library.Updates);
            Assert.Same(item, update.Item);
            Assert.Equal(ItemUpdateType.MetadataImport, update.Reason);
            Assert.Equal(TimeSpan.FromMinutes(42).Ticks, item.RunTimeTicks);
            Assert.Equal(remoteSize, item.Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TryWriteAsync_RollsBackStreamFieldsAndSizeWhenUpdateThrows()
    {
        const long remoteSize = 8L * 1024 * 1024;
        var path = WriteStrm("http://example.invalid/remote.mkv\n");
        try
        {
            var originalSize = new FileInfo(path).Length;
            var item = CreateScrapedEpisode();
            item.Id = Guid.NewGuid();
            item.Path = path;
            item.Size = originalSize;
            item.DateLastRefreshed = DateTime.UtcNow;

            var harness = new WriteServiceHarness(item);
            harness.Library.ThrowOnUpdate = new InvalidOperationException("simulated db error");

            var wrote = await harness.Service.TryWriteAsync(item, remoteSize, CancellationToken.None);

            Assert.False(wrote);
            Assert.Null(item.RunTimeTicks);
            Assert.Null(item.Container);
            Assert.Equal(originalSize, item.Size);
            Assert.Empty(harness.Streams.SavedStreams);
            Assert.Empty(harness.Attachments.SavedAttachments);
            Assert.Empty(harness.Chapters.SavedChapters);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteStrm(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"faststrm-streamwrite-{Guid.NewGuid():N}.strm");
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class WriteServiceHarness
    {
        public WriteServiceHarness(BaseItem initialItem, Action<FakeLibraryProxy>? onProbe = null)
        {
            var libraryProxy = DispatchProxy.Create<ILibraryManager, FakeLibraryProxy>();
            Library = (FakeLibraryProxy)(object)libraryProxy;
            Library.CurrentItem = initialItem;

            var encoderProxy = DispatchProxy.Create<IMediaEncoder, FakeEncoderProxy>();
            var encoder = (FakeEncoderProxy)(object)encoderProxy;
            encoder.OnGetMediaInfo = () =>
            {
                onProbe?.Invoke(Library);
                return new MediaInfo
                {
                    RunTimeTicks = TimeSpan.FromMinutes(42).Ticks,
                    Bitrate = 12_345_678,
                    Container = "mkv",
                    MediaStreams = new List<MediaStream>
                    {
                        new() { Index = 0, Type = MediaStreamType.Video, Codec = "hevc", Width = 3840, Height = 2160 },
                        new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac" }
                    },
                    MediaAttachments = new[] { new MediaAttachment { Codec = "ttf", FileName = "font.ttf" } },
                    Chapters = new[] { new ChapterInfo { Name = "Intro", StartPositionTicks = 0 } }
                };
            };

            var streamProxy = DispatchProxy.Create<IMediaStreamRepository, FakeStreamRepoProxy>();
            Streams = (FakeStreamRepoProxy)(object)streamProxy;

            var attachmentProxy = DispatchProxy.Create<IMediaAttachmentRepository, FakeAttachmentRepoProxy>();
            Attachments = (FakeAttachmentRepoProxy)(object)attachmentProxy;

            var chapterProxy = DispatchProxy.Create<IChapterRepository, FakeChapterRepoProxy>();
            Chapters = (FakeChapterRepoProxy)(object)chapterProxy;

            Service = new StreamInfoWriteService(
                encoderProxy,
                streamProxy,
                attachmentProxy,
                chapterProxy,
                libraryProxy,
                NullLogger<StreamInfoWriteService>.Instance);
        }

        public FakeLibraryProxy Library { get; }

        public FakeStreamRepoProxy Streams { get; }

        public FakeAttachmentRepoProxy Attachments { get; }

        public FakeChapterRepoProxy Chapters { get; }

        public StreamInfoWriteService Service { get; }
    }

    public class FakeLibraryProxy : DispatchProxy
    {
        public BaseItem? CurrentItem { get; set; }

        public Exception? ThrowOnUpdate { get; set; }

        public List<(BaseItem Item, ItemUpdateType Reason)> Updates { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(ILibraryManager.GetItemById):
                    return args is [Guid id] && CurrentItem?.Id == id ? CurrentItem : null;
                case nameof(ILibraryManager.GetLibraryOptions):
                    return new LibraryOptions();
                case nameof(ILibraryManager.UpdateItemAsync):
                    if (ThrowOnUpdate is not null)
                    {
                        return Task.FromException(ThrowOnUpdate);
                    }

                    Updates.Add(((BaseItem)args![0]!, (ItemUpdateType)args[2]!));
                    return Task.CompletedTask;
                default:
                    return targetMethod is not null
                           && targetMethod.ReturnType != typeof(void)
                           && targetMethod.ReturnType.IsValueType
                        ? Activator.CreateInstance(targetMethod.ReturnType)
                        : null;
            }
        }
    }

    public class FakeEncoderProxy : DispatchProxy
    {
        public Func<MediaInfo>? OnGetMediaInfo { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IMediaEncoder.GetMediaInfo))
            {
                return Task.FromResult(OnGetMediaInfo!());
            }

            return targetMethod is not null
                   && targetMethod.ReturnType != typeof(void)
                   && targetMethod.ReturnType.IsValueType
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }

    public class FakeStreamRepoProxy : DispatchProxy
    {
        public IReadOnlyList<MediaStream> SavedStreams { get; private set; } = Array.Empty<MediaStream>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IMediaStreamRepository.GetMediaStreams):
                    return SavedStreams;
                case nameof(IMediaStreamRepository.SaveMediaStreams):
                    SavedStreams = new List<MediaStream>((IReadOnlyList<MediaStream>)args![1]!);
                    return null;
                default:
                    return null;
            }
        }
    }

    public class FakeAttachmentRepoProxy : DispatchProxy
    {
        public IReadOnlyList<MediaAttachment> SavedAttachments { get; private set; } = Array.Empty<MediaAttachment>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IMediaAttachmentRepository.GetMediaAttachments):
                    return SavedAttachments;
                case nameof(IMediaAttachmentRepository.SaveMediaAttachments):
                    SavedAttachments = new List<MediaAttachment>((IReadOnlyList<MediaAttachment>)args![1]!);
                    return null;
                default:
                    return null;
            }
        }
    }

    public class FakeChapterRepoProxy : DispatchProxy
    {
        public IReadOnlyList<ChapterInfo> SavedChapters { get; private set; } = Array.Empty<ChapterInfo>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IChapterRepository.GetChapters):
                    return SavedChapters;
                case nameof(IChapterRepository.SaveChapters):
                    SavedChapters = new List<ChapterInfo>((IReadOnlyList<ChapterInfo>)args![1]!);
                    return null;
                default:
                    return null;
            }
        }
    }
}
