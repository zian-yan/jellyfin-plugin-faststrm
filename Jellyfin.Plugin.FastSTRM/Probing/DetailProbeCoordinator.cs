using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Configuration;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

/// <summary>
/// Coordinates the admin-only single-series/movie probe: start decision, run state snapshot and
/// the per-candidate loop. Probing primitives and the background run state machine stay in
/// <see cref="ProbeService"/> and are supplied as callbacks.
/// </summary>
internal sealed class DetailProbeCoordinator
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger _logger;
    private readonly Func<Func<CancellationTokenSource, int, Task>, string, string, bool, Action?, bool> _startBackground;
    private readonly Func<BaseItem, CancellationToken, Task<bool>> _probeCandidate;
    private readonly Action<int, int> _setRunTotal;
    private readonly Action<int, CancellationTokenSource> _finishRun;
    private readonly Action _queueSummaryRefresh;
    private readonly object _detailProbeLock = new();

    private Guid _detailProbeItemId;
    private string _detailProbeRunState = "Idle";
    private int _detailProbeRunTotal;
    private int _detailProbeProcessed;
    private int _detailProbeSupplemented;
    private int _detailProbeFailed;
    private string _detailProbeMessageCode = "None";

    public DetailProbeCoordinator(
        ILibraryManager libraryManager,
        ILogger logger,
        Func<Func<CancellationTokenSource, int, Task>, string, string, bool, Action?, bool> startBackground,
        Func<BaseItem, CancellationToken, Task<bool>> probeCandidate,
        Action<int, int> setRunTotal,
        Action<int, CancellationTokenSource> finishRun,
        Action queueSummaryRefresh)
    {
        _libraryManager = libraryManager;
        _logger = logger;
        _startBackground = startBackground;
        _probeCandidate = probeCandidate;
        _setRunTotal = setRunTotal;
        _finishRun = finishRun;
        _queueSummaryRefresh = queueSummaryRefresh;
    }

    public SeriesProbeStartResult Start(Guid itemId)
    {
        if (itemId == Guid.Empty || TryGetProbeTarget(itemId) is null)
        {
            return SeriesProbeStartResult.NotFound;
        }

        var started = _startBackground(
            (cts, generation) => RunAsync(itemId, cts, generation),
            "Running",
            "FastSTRM: Unable to start the single-item probe task",
            true,
            () => ResetRun(itemId));

        return started ? SeriesProbeStartResult.Started : SeriesProbeStartResult.Busy;
    }

    public SeriesProbeStatus? GetStatus(Guid itemId)
    {
        if (itemId == Guid.Empty)
        {
            return null;
        }

        var target = TryGetProbeTarget(itemId);
        if (target is null)
        {
            return null;
        }

        var items = GetProbeTargetStrmItems(target, CancellationToken.None);
        var probed = 0;
        foreach (var item in items)
        {
            if (StrmItem.HasStreamInfo(item))
            {
                probed++;
            }
        }

        var state = "Idle";
        var runTotal = 0;
        var processed = 0;
        var supplemented = 0;
        var failed = 0;
        var messageCode = "None";

        lock (_detailProbeLock)
        {
            if (_detailProbeItemId == itemId)
            {
                state = _detailProbeRunState;
                runTotal = _detailProbeRunTotal;
                processed = _detailProbeProcessed;
                supplemented = _detailProbeSupplemented;
                failed = _detailProbeFailed;
                messageCode = _detailProbeMessageCode;
            }
        }

        return new SeriesProbeStatus(
            itemId,
            target.Name ?? string.Empty,
            state,
            state == "Completed" && failed == 0,
            items.Count,
            probed,
            Math.Max(0, items.Count - probed),
            runTotal,
            processed,
            supplemented,
            failed,
            string.Empty,
            target is Movie ? "Movie" : "Series",
            messageCode);
    }

    private async Task RunAsync(Guid itemId, CancellationTokenSource cts, int generation)
    {
        var ct = cts.Token;
        var supplemented = 0;
        var failed = 0;
        var processed = 0;

        try
        {
            var candidateIds = TryCollectCandidateIds(itemId, ct);
            if (candidateIds is null)
            {
                SetResult(itemId, "Failed", 0, 0, 0, "TargetNotFound");
                return;
            }

            var total = candidateIds.Length;

            _setRunTotal(generation, total);

            lock (_detailProbeLock)
            {
                if (_detailProbeItemId == itemId)
                {
                    _detailProbeRunTotal = total;
                }
            }

            if (total == 0)
            {
                SetResult(itemId, "Completed", 0, 0, 0, "NoUnprobedItems");
                return;
            }

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = GetConfiguredProbeLimit(),
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(candidateIds, options, async (candidateId, token) =>
            {
                var succeeded = false;
                try
                {
                    var item = _libraryManager.GetItemById(candidateId);
                    if (item is null || !StrmItem.IsStrm(item))
                    {
                        succeeded = false;
                    }
                    else if (StrmItem.HasStreamInfo(item))
                    {
                        succeeded = true;
                    }
                    else
                    {
                        succeeded = await _probeCandidate(item, token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (succeeded)
                    {
                        Interlocked.Increment(ref supplemented);
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                    }

                    var done = Interlocked.Increment(ref processed);
                    lock (_detailProbeLock)
                    {
                        if (_detailProbeItemId == itemId)
                        {
                            _detailProbeProcessed = done;
                            _detailProbeSupplemented = Volatile.Read(ref supplemented);
                            _detailProbeFailed = Volatile.Read(ref failed);
                        }
                    }
                }
            }).ConfigureAwait(false);

            var messageCode = failed > 0 ? "CompletedWithFailures" : "Completed";
            SetResult(itemId, "Completed", processed, supplemented, failed, messageCode);
            _logger.LogInformation(
                "FastSTRM: Single-item probe of {ItemId} completed: supplemented {Supplemented}/{Total} item(s), failed {Failed}",
                itemId,
                supplemented,
                total,
                failed);
        }
        catch (OperationCanceledException)
        {
            SetResult(itemId, "Cancelled", processed, supplemented, failed, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FastSTRM: Single-item probe failed unexpectedly");
            SetResult(itemId, "Failed", processed, supplemented, failed, "Failed");
        }
        finally
        {
            _queueSummaryRefresh();
            _finishRun(generation, cts);
        }
    }

    private void ResetRun(Guid itemId)
    {
        lock (_detailProbeLock)
        {
            _detailProbeItemId = itemId;
            _detailProbeRunState = "Running";
            _detailProbeRunTotal = 0;
            _detailProbeProcessed = 0;
            _detailProbeSupplemented = 0;
            _detailProbeFailed = 0;
            _detailProbeMessageCode = "None";
        }
    }

    private void SetResult(
        Guid itemId,
        string state,
        int processed,
        int supplemented,
        int failed,
        string messageCode)
    {
        lock (_detailProbeLock)
        {
            if (_detailProbeItemId != itemId)
            {
                return;
            }

            _detailProbeRunState = state;
            _detailProbeProcessed = processed;
            _detailProbeSupplemented = supplemented;
            _detailProbeFailed = failed;
            _detailProbeMessageCode = messageCode;
        }
    }

    private Guid[]? TryCollectCandidateIds(Guid itemId, CancellationToken ct)
    {
        var target = TryGetProbeTarget(itemId);
        if (target is null)
        {
            return null;
        }

        var candidates = SeriesProbeSelection.SelectCandidates(GetProbeTargetStrmItems(target, ct));
        var ids = new Guid[candidates.Count];
        for (var index = 0; index < candidates.Count; index++)
        {
            ids[index] = candidates[index].Id;
        }

        return ids;
    }

    private BaseItem? TryGetProbeTarget(Guid itemId)
    {
        try
        {
            var item = _libraryManager.GetItemById(itemId);
            return SeriesProbeSelection.IsProbeTarget(item) ? item : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to load the single-item probe target {ItemId}", itemId);
            return null;
        }
    }

    private IReadOnlyList<BaseItem> GetProbeTargetStrmItems(BaseItem target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (target is Movie movie)
        {
            return StrmItem.IsStrm(movie) ? new List<BaseItem> { movie } : Array.Empty<BaseItem>();
        }

        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            AncestorIds = new[] { target.Id },
            Recursive = true,
            MediaTypes = new[] { MediaType.Video }
        });

        var result = new List<BaseItem>();
        foreach (var item in items)
        {
            if (item is not null && StrmItem.IsStrm(item))
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static int GetConfiguredProbeLimit()
        => Plugin.Instance?.Configuration?.GetMaxConcurrentProbes() ?? PluginConfiguration.MinConcurrentProbes;
}
