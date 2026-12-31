using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

/// <summary>
/// Clears the stored stream info and remote size of every .strm item so a later probe can
/// rebuild it. Shares the single background run state with the probe service.
/// </summary>
internal sealed class StreamInfoCleanupRunner
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaStreamRepository _mediaStreams;
    private readonly RemoteSizeService _remoteSize;
    private readonly ProbeRunState _runState;
    private readonly ProbeSummaryService _summary;
    private readonly ILogger _logger;

    public StreamInfoCleanupRunner(
        ILibraryManager libraryManager,
        IMediaStreamRepository mediaStreams,
        RemoteSizeService remoteSize,
        ProbeRunState runState,
        ProbeSummaryService summary,
        ILogger logger)
    {
        _libraryManager = libraryManager;
        _mediaStreams = mediaStreams;
        _remoteSize = remoteSize;
        _runState = runState;
        _summary = summary;
        _logger = logger;
    }

    public async Task RunAsync(CancellationTokenSource cts, int generation)
    {
        var ct = cts.Token;

        try
        {
            var itemIds = _summary.GetStrmItemIds(forceRefresh: true, ct);
            var total = itemIds.Count;

            _runState.SetTotal(generation, total);

            var index = 0;
            var cleared = 0;
            _runState.ResetProgressLog();

            _remoteSize.ClearCache();

            foreach (var itemId in itemIds)
            {
                ct.ThrowIfCancellationRequested();

                var item = _libraryManager.GetItemById(itemId);
                if (item is null || !StrmItem.IsStrm(item))
                {
                    _runState.IncrementProcessed();
                    continue;
                }

                var name = LogSafe.Name(item, LogSafe.MaxDisplayedLength);
                _runState.CurrentItemName = name;
                _runState.LogProgress(Interlocked.Increment(ref index), total, name);

                try
                {
                    _mediaStreams.SaveMediaStreams(item.Id, Array.Empty<MediaStream>(), ct);

                    item.RunTimeTicks = null;
                    item.Size = ReadStrmFileLength(item);

                    await _libraryManager
                        .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataImport, ct)
                        .ConfigureAwait(false);

                    _remoteSize.Forget(item.Id);
                    cleared++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "FastSTRM: Unable to clear the stream info of {Name}", name);
                }

                _runState.IncrementProcessed();
            }

            _logger.LogInformation(
                "FastSTRM: Cleared the stream info and stored size of {Cleared}/{Total} .strm item(s), which a probe can rebuild",
                cleared,
                total);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("FastSTRM: Stream-info cleanup was cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FastSTRM: Stream-info cleanup failed");
        }
        finally
        {
            _remoteSize.ClearCache();
            _runState.FinishRun(generation, cts);
        }
    }

    private static long? ReadStrmFileLength(BaseItem item)
    {
        try
        {
            return string.IsNullOrEmpty(item.Path) ? null : new FileInfo(item.Path).Length;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
