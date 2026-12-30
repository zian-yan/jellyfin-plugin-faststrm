using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing.Iso;

public sealed class IsoMediaProbeService
{
    private const long DefaultSampleBytes = 5L * 1024 * 1024;

    private const int RangeBlockSize = 256 * 1024;

    private const int MaxRangeRequests = 2048;

    private static readonly TimeSpan RangeRequestTimeout = TimeSpan.FromSeconds(20);

    private static readonly HttpClient SharedProbeClient = CreateProbeClient();

    private static HttpClient CreateProbeClient()
    {
        var client = new HttpClient(StreamHttpTransport.CreateHandler(false, 1))
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FastSTRM/3.4 (+jellyfin)");
        return client;
    }

    private readonly IMediaEncoder _mediaEncoder;

    private readonly IChapterRepository _chapters;

    private readonly IMediaStreamRepository _streams;

    private readonly ILibraryManager _library;

    private readonly IApplicationPaths _applicationPaths;

    private readonly ILogger<IsoMediaProbeService> _logger;

    public IsoMediaProbeService(
        IMediaEncoder mediaEncoder,
        IChapterRepository chapters,
        IMediaStreamRepository streams,
        ILibraryManager library,
        IApplicationPaths applicationPaths,
        ILogger<IsoMediaProbeService> logger)
    {
        _mediaEncoder = mediaEncoder;
        _chapters = chapters;
        _streams = streams;
        _library = library;
        _applicationPaths = applicationPaths;
        _logger = logger;
    }

    internal async Task<IsoProbeResult> ProbeAsync(BaseItem item, string url, CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration;
        if (configuration is not { EnableIsoProbe: true })
        {
            return IsoProbeResult.Failed(IsoProbeStatus.UnsupportedImage, "ISO probing is disabled.");
        }

        var timeout = TimeSpan.FromSeconds(configuration.GetIsoProbeTimeoutSeconds());
        var maxBytes = configuration.GetIsoProbeMaxDownloadMegabytes() * 1024L * 1024L;
        var preferredDurationSeconds = item.RunTimeTicks is > 0
            ? TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds
            : (double?)null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        IsoProbeResult result;
        try
        {
            result = await ProbeCoreAsync(url, preferredDurationSeconds, maxBytes, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return IsoProbeResult.Failed(IsoProbeStatus.Timeout, "The ISO probe exceeded its time limit.");
        }

        if (!result.Succeeded)
        {
            return result;
        }

        try
        {
            await PersistAsync(item, result, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: The ISO probe for {Name} could not be saved", LogSafeName(item));
            return result with
            {
                Status = IsoProbeStatus.InvalidData,
                Detail = "The ISO was read, but its metadata could not be saved: " + ex.Message
            };
        }
    }

    private async Task<IsoProbeResult> ProbeCoreAsync(
        string url,
        double? preferredDurationSeconds,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !StreamHttpTransport.IsHttpScheme(uri))
        {
            return IsoProbeResult.Failed(IsoProbeStatus.Unreachable, "The .strm target is not an http(s) URL.");
        }

        var sampleBudget = Math.Min(DefaultSampleBytes, Math.Max(RangeBlockSize, maxBytes / 2));
        var requestBudget = Math.Min(MaxRangeRequests, Math.Max(64, (int)(maxBytes / RangeBlockSize) * 8));
        var sharedBudget = new IsoProbeBudget(maxBytes, requestBudget);
        var client = SharedProbeClient;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IsoImage? image = null;
            HttpIsoSource? source = null;
            string? samplePath = null;
            string? secondSamplePath = null;
            try
            {
                source = new HttpIsoSource(
                    uri,
                    client,
                    StreamHttpTransport.AllowPrivateNetworkTargets(),
                    RangeBlockSize,
                    sharedBudget,
                    RangeRequestTimeout,
                    cancellationToken);

                image = IsoImageReader.Open(source, preferredDurationSeconds, cancellationToken);
                var tempDirectory = Path.Combine(
                    string.IsNullOrWhiteSpace(_applicationPaths.CachePath)
                        ? Path.GetTempPath()
                        : _applicationPaths.CachePath,
                    "FastSTRM",
                    "iso-probe");
                samplePath = IsoProbeSampleBuilder.Build(image, tempDirectory, sampleBudget, cancellationToken);

                var runner = new FfprobeRunner(_mediaEncoder);
                var detected = await runner.ProbeAsync(samplePath, cancellationToken).ConfigureAwait(false);
                if (NeedsSecondSample(image.Playlist, detected)
                    && source.BytesRead + sampleBudget <= maxBytes)
                {
                    try
                    {
                        secondSamplePath = IsoProbeSampleBuilder.Build(
                            image,
                            tempDirectory,
                            sampleBudget,
                            cancellationToken,
                            startFraction: 0.25);
                        var second = await runner.ProbeAsync(secondSamplePath, cancellationToken).ConfigureAwait(false);
                        if (RelevantStreamCount(second) > RelevantStreamCount(detected))
                        {
                            detected = second;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (IsoProbeException ex)
                    {
                        _logger.LogDebug(
                            "FastSTRM: The second ISO sample did not add usable streams; keeping the first sample ({Reason})",
                            ex.Message);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "FastSTRM: The second ISO sample failed; keeping the first sample");
                    }
                }

                var merged = IsoMetadataMerger.Merge(detected, image.Playlist);
                return new IsoProbeResult(
                    IsoProbeStatus.Probed,
                    "ok",
                    image.Playlist.Name,
                    source.Length,
                    merged.Runtime,
                    merged.Streams,
                    merged.ChapterSeconds,
                    sharedBudget.BytesRead,
                    sharedBudget.RequestCount);
            }
            catch (IsoProbeException ex) when (ex.Status == IsoProbeStatus.ContentChanged && attempt == 0)
            {
                _logger.LogDebug(
                    "FastSTRM: The HTTP ISO changed during the first probe attempt; retrying once ({Reason})",
                    ex.Message);
                continue;
            }
            catch (IsoProbeException ex)
            {
                return IsoProbeResult.Failed(
                    ex.Status,
                    ex.Message,
                    source?.BytesRead ?? 0,
                    source?.RequestCount ?? 0);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return IsoProbeResult.Failed(
                    IsoProbeStatus.InvalidData,
                    "The ISO probe failed: " + ex.Message,
                    source?.BytesRead ?? 0,
                    source?.RequestCount ?? 0);
            }
            finally
            {
                image?.Dispose();
                source?.Dispose();
                if (samplePath is not null)
                {
                    TryDeleteSample(samplePath);
                }

                if (secondSamplePath is not null)
                {
                    TryDeleteSample(secondSamplePath);
                }
            }
        }

        return IsoProbeResult.Failed(IsoProbeStatus.ContentChanged, "The HTTP ISO kept changing while it was probed.");
    }

    private static bool NeedsSecondSample(BlurayPlaylist playlist, IReadOnlyList<IsoProbeStream> detected)
        => playlist.VideoStreamCount > detected.Count(stream => stream.Stream.Type == MediaStreamType.Video)
           || playlist.AudioStreamCount > detected.Count(stream => stream.Stream.Type == MediaStreamType.Audio)
           || playlist.SubtitleStreamCount > detected.Count(stream => stream.Stream.Type == MediaStreamType.Subtitle);

    private static int RelevantStreamCount(IReadOnlyList<IsoProbeStream> streams)
        => streams.Count(stream => stream.Stream.Type is MediaStreamType.Video or MediaStreamType.Audio or MediaStreamType.Subtitle);

    private void TryDeleteSample(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to delete a temporary ISO probe sample");
        }
    }

    private async Task PersistAsync(BaseItem item, IsoProbeResult result, CancellationToken cancellationToken)
    {
        var current = _library.GetItemById(item.Id);
        if (current is null)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The library item no longer exists.");
        }

        var oldStreams = (_streams
                             .GetMediaStreams(new MediaStreamQuery { ItemId = current.Id })
                          ?? Array.Empty<MediaStream>())
            .ToArray();
        var oldChapters = _chapters.GetChapters(current.Id)?.ToArray() ?? Array.Empty<ChapterInfo>();
        var oldRuntimeTicks = current.RunTimeTicks;
        var oldSize = current.Size;

        var wroteStreams = false;
        var wroteChapters = false;
        try
        {
            _streams.SaveMediaStreams(current.Id, result.Streams, cancellationToken);
            wroteStreams = true;

            if (oldChapters.Length == 0 && result.ChapterSeconds.Count > 0)
            {
                var chapters = result.ChapterSeconds
                    .Select((seconds, index) => new ChapterInfo
                    {
                        StartPositionTicks = TimeSpan.FromSeconds(seconds).Ticks,
                        Name = "Chapter " + (index + 1)
                    })
                    .ToArray();
                _chapters.SaveChapters(current.Id, chapters);
                wroteChapters = true;
            }

            current.RunTimeTicks = result.Runtime is { Ticks: > 0 } runtime ? runtime.Ticks : null;
            current.Size = result.SourceLength ?? oldSize;
            await _library
                .UpdateItemAsync(current, current.GetParent(), ItemUpdateType.MetadataImport, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            current.RunTimeTicks = oldRuntimeTicks;
            current.Size = oldSize;
            if (wroteChapters)
            {
                try
                {
                    _chapters.SaveChapters(current.Id, oldChapters);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "FastSTRM: Unable to roll back ISO chapters");
                }
            }

            if (wroteStreams)
            {
                try
                {
                    _streams.SaveMediaStreams(current.Id, oldStreams, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "FastSTRM: Unable to roll back ISO media streams");
                }
            }

            throw;
        }
    }

    private static string LogSafeName(BaseItem item)
        => FastSTRM.Common.LogSafe.Name(item, FastSTRM.Common.LogSafe.MaxLoggedLength);
}
