using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;
using MediaInfo = MediaBrowser.Model.MediaInfo.MediaInfo;
using MediaSourceInfo = MediaBrowser.Model.Dto.MediaSourceInfo;

namespace FastSTRM.Probing;

/// <summary>
/// Writes the stream-derived fields of a .strm video without going through Jellyfin's metadata
/// refresh pipeline. Unlike a probe through <c>FFProbeVideoInfo</c> this type never calls
/// <c>FetchEmbeddedInfo</c>/<c>FetchPeople</c> and never reads or writes a scraped metadata field.
/// The write is limited to the fields listed in <see cref="ApplyStreamFields"/>.
/// </summary>
public sealed class StreamInfoWriteService
{
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IMediaStreamRepository _mediaStreams;
    private readonly IMediaAttachmentRepository _mediaAttachments;
    private readonly IChapterRepository _chapters;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<StreamInfoWriteService> _logger;

    public StreamInfoWriteService(
        IMediaEncoder mediaEncoder,
        IMediaStreamRepository mediaStreams,
        IMediaAttachmentRepository mediaAttachments,
        IChapterRepository chapters,
        ILibraryManager libraryManager,
        ILogger<StreamInfoWriteService> logger)
    {
        _mediaEncoder = mediaEncoder;
        _mediaStreams = mediaStreams;
        _mediaAttachments = mediaAttachments;
        _chapters = chapters;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Probes the remote stream with <see cref="IMediaEncoder.GetMediaInfo"/> and persists only
    /// stream information. Returns <c>false</c> without writing when no media information is available.
    /// </summary>
    public Task<bool> TryWriteAsync(BaseItem item, CancellationToken cancellationToken)
        => TryWriteAsync(item, remoteSize: null, cancellationToken);

    /// <summary>
    /// Probes the remote stream with <see cref="IMediaEncoder.GetMediaInfo"/> and persists only
    /// stream information (plus an optional resolved remote size) in a single repository update.
    /// Returns <c>false</c> without writing when no media information is available.
    /// </summary>
    public async Task<bool> TryWriteAsync(BaseItem item, long? remoteSize, CancellationToken cancellationToken)
    {
        if (item is not Video video || !StrmItem.TryReadRemoteUrl(video.Path, out var url))
        {
            return false;
        }

        MediaInfo? mediaInfo;
        try
        {
            mediaInfo = await _mediaEncoder.GetMediaInfo(CreateRequest(video, url), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "FastSTRM: Independent stream-info probe failed for {Name}",
                LogSafe.Name(video, LogSafe.MaxLoggedLength));
            return false;
        }

        if (mediaInfo is null)
        {
            _logger.LogWarning(
                "FastSTRM: Independent stream-info probe returned no media information for {Name}",
                LogSafe.Name(video, LogSafe.MaxLoggedLength));
            return false;
        }

        return await PersistAsync(video.Id, mediaInfo, remoteSize, cancellationToken).ConfigureAwait(false);
    }

    internal static MediaInfoRequest CreateRequest(Video video, string url)
        => new()
        {
            ExtractChapters = true,
            MediaType = DlnaProfileType.Video,
            MediaSource = new MediaSourceInfo
            {
                Path = url,
                Protocol = MediaProtocol.Http,
                VideoType = video.VideoType,
                IsoType = video.IsoType
            }
        };

    /// <summary>
    /// Applies a previously built <see cref="MediaInfo"/> to the item, then saves only the stream
    /// fields. Kept internal so the whitelist can be tested without an encoder.
    /// </summary>
    internal static void ApplyStreamFields(
        Video video,
        MediaInfo mediaInfo,
        IReadOnlyList<MediaStream> streams,
        bool hasSubtitles)
    {
        var videoStream = streams.FirstOrDefault(i => i.Type == MediaStreamType.Video);

        video.TotalBitrate = mediaInfo.Bitrate;
        video.RunTimeTicks = mediaInfo.RunTimeTicks;
        video.Container = mediaInfo.Container;
        video.Timestamp = mediaInfo.Timestamp;
        video.Video3DFormat ??= mediaInfo.Video3DFormat;
        video.Width = videoStream?.Width ?? 0;
        video.Height = videoStream?.Height ?? 0;
        video.DefaultVideoStreamIndex = videoStream?.Index;
        video.HasSubtitles = hasSubtitles;
    }

    private async Task<bool> PersistAsync(
        Guid itemId,
        MediaInfo mediaInfo,
        long? remoteSize,
        CancellationToken cancellationToken)
    {
        if (_libraryManager.GetItemById(itemId) is not Video video)
        {
            return false;
        }

        var streams = mediaInfo.MediaStreams?.ToList() ?? new List<MediaStream>();
        if (streams.Count == 0)
        {
            _logger.LogWarning(
                "FastSTRM: Independent stream-info probe found no streams for {Name}",
                LogSafe.Name(video, LogSafe.MaxLoggedLength));
            return false;
        }

        var oldStreams = (_mediaStreams.GetMediaStreams(new MediaStreamQuery { ItemId = itemId })
                          ?? Array.Empty<MediaStream>()).ToArray();
        var oldAttachments = _mediaAttachments.GetMediaAttachments(new MediaAttachmentQuery { ItemId = itemId })
                             ?? Array.Empty<MediaAttachment>();
        var oldChapters = _chapters.GetChapters(itemId)?.ToArray() ?? Array.Empty<ChapterInfo>();

        // Preserve external stream rows: this writer never enumerates sidecar files itself.
        streams.AddRange(oldStreams.Where(stream => stream.IsExternal));
        for (var i = 0; i < streams.Count; i++)
        {
            streams[i].Index = i;
        }

        ApplyEmbeddedSubtitlePolicy(video, streams);
        var hasSubtitles = streams.Any(stream => stream.Type == MediaStreamType.Subtitle);

        var attachments = mediaInfo.MediaAttachments ?? Array.Empty<MediaAttachment>();
        var chapters = mediaInfo.Chapters ?? Array.Empty<ChapterInfo>();
        var writeChapters = oldChapters.Length == 0 && chapters.Length > 0;

        var oldRunTimeTicks = video.RunTimeTicks;
        var oldTotalBitrate = video.TotalBitrate;
        var oldContainer = video.Container;
        var oldWidth = video.Width;
        var oldHeight = video.Height;
        var oldDefaultVideoStreamIndex = video.DefaultVideoStreamIndex;
        var oldHasSubtitles = video.HasSubtitles;
        var oldVideo3DFormat = video.Video3DFormat;
        var oldTimestamp = video.Timestamp;
        var oldSize = video.Size;

        var wroteStreams = false;
        var wroteAttachments = false;
        var wroteChapters = false;

        try
        {
            _mediaStreams.SaveMediaStreams(itemId, streams, cancellationToken);
            wroteStreams = true;
            _mediaAttachments.SaveMediaAttachments(itemId, attachments, cancellationToken);
            wroteAttachments = true;
            if (writeChapters)
            {
                _chapters.SaveChapters(itemId, chapters);
                wroteChapters = true;
            }

            ApplyStreamFields(video, mediaInfo, streams, hasSubtitles);
            if (remoteSize is long resolvedSize
                && resolvedSize != video.Size
                && RemoteSizeService.NeedsRemoteSize(video))
            {
                video.Size = resolvedSize;
            }

            await _libraryManager
                .UpdateItemAsync(video, video.GetParent(), ItemUpdateType.MetadataImport, cancellationToken)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "FastSTRM: Independent stream-info writer updated {Name} (RunTimeTicks={RunTimeTicks}, Streams={Streams})",
                LogSafe.Name(video, LogSafe.MaxLoggedLength),
                video.RunTimeTicks,
                streams.Count);
            return true;
        }
        catch (OperationCanceledException)
        {
            Rollback(video, oldStreams, oldAttachments, oldChapters,
                oldRunTimeTicks, oldTotalBitrate, oldContainer, oldWidth, oldHeight,
                oldDefaultVideoStreamIndex, oldHasSubtitles, oldVideo3DFormat, oldTimestamp, oldSize,
                wroteStreams, wroteAttachments, wroteChapters);
            throw;
        }
        catch (Exception ex)
        {
            Rollback(video, oldStreams, oldAttachments, oldChapters,
                oldRunTimeTicks, oldTotalBitrate, oldContainer, oldWidth, oldHeight,
                oldDefaultVideoStreamIndex, oldHasSubtitles, oldVideo3DFormat, oldTimestamp, oldSize,
                wroteStreams, wroteAttachments, wroteChapters);
            _logger.LogWarning(
                ex,
                "FastSTRM: Unable to persist independent stream information for {Name}",
                LogSafe.Name(video, LogSafe.MaxLoggedLength));
            return false;
        }
    }

    private void ApplyEmbeddedSubtitlePolicy(Video video, List<MediaStream> streams)
    {
        var libraryOptions = _libraryManager.GetLibraryOptions(video);
        if (libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowText
            || libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowNone)
        {
            streams.RemoveAll(i => i.Type == MediaStreamType.Subtitle && !i.IsExternal && !i.IsTextSubtitleStream);
        }

        if (libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowImage
            || libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowNone)
        {
            streams.RemoveAll(i => i.Type == MediaStreamType.Subtitle && !i.IsExternal && i.IsTextSubtitleStream);
        }
    }

    private void Rollback(
        Video video,
        MediaStream[] oldStreams,
        IReadOnlyList<MediaAttachment> oldAttachments,
        ChapterInfo[] oldChapters,
        long? oldRunTimeTicks,
        int? oldTotalBitrate,
        string? oldContainer,
        int oldWidth,
        int oldHeight,
        int? oldDefaultVideoStreamIndex,
        bool oldHasSubtitles,
        Video3DFormat? oldVideo3DFormat,
        TransportStreamTimestamp? oldTimestamp,
        long? oldSize,
        bool wroteStreams,
        bool wroteAttachments,
        bool wroteChapters)
    {
        video.RunTimeTicks = oldRunTimeTicks;
        video.TotalBitrate = oldTotalBitrate;
        video.Container = oldContainer;
        video.Width = oldWidth;
        video.Height = oldHeight;
        video.DefaultVideoStreamIndex = oldDefaultVideoStreamIndex;
        video.HasSubtitles = oldHasSubtitles;
        video.Video3DFormat = oldVideo3DFormat;
        video.Timestamp = oldTimestamp;
        video.Size = oldSize;

        try
        {
            if (wroteStreams)
            {
                _mediaStreams.SaveMediaStreams(video.Id, oldStreams, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Unable to roll back stream information for {Name}", LogSafe.Name(video, LogSafe.MaxLoggedLength));
        }

        try
        {
            if (wroteAttachments)
            {
                _mediaAttachments.SaveMediaAttachments(video.Id, oldAttachments, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Unable to roll back media attachments for {Name}", LogSafe.Name(video, LogSafe.MaxLoggedLength));
        }

        try
        {
            if (wroteChapters)
            {
                _chapters.SaveChapters(video.Id, oldChapters);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Unable to roll back chapters for {Name}", LogSafe.Name(video, LogSafe.MaxLoggedLength));
        }
    }
}
