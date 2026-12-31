using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

/// <summary>
/// Caches the .strm item snapshot and the probed/unprobed summary with a short TTL, and
/// invalidates both when the library reports item changes.
/// </summary>
internal sealed class ProbeSummaryService
{
    private const int BatchSize = 512;

    private static readonly TimeSpan SummaryCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StrmListCacheTtl = TimeSpan.FromMinutes(5);

    private readonly ILibraryManager _libraryManager;
    private readonly ILogger _logger;
    private readonly object _summaryLock = new();

    private volatile SummarySnapshot? _summaryCache;
    private volatile StrmIdSnapshot? _strmIds;
    private int _libraryRevision;
    private int _summaryRefreshRunning;

    public ProbeSummaryService(ILibraryManager libraryManager, ILogger logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public (int Total, int Probed, int Unprobed, int SizeMissing) GetSummary(bool forceRefresh = false)
    {
        var cached = _summaryCache;

        if (cached is null || forceRefresh)
        {
            QueueSummaryRefresh();
            return cached?.ToTuple() ?? default;
        }

        if (!IsFresh(cached.UtcTicks, DateTime.UtcNow.Ticks, SummaryCacheTtl))
        {
            QueueSummaryRefresh();
        }

        return cached.ToTuple();
    }

    public void QueueSummaryRefresh()
    {
        if (Interlocked.CompareExchange(ref _summaryRefreshRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Yield();
                ComputeSummary();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "FastSTRM: Unable to refresh the .strm summary in the background");
            }
            finally
            {
                Volatile.Write(ref _summaryRefreshRunning, 0);
            }
        });
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _libraryRevision);
        _strmIds = null;
    }

    public IReadOnlyList<Guid> GetStrmItemIds(bool forceRefresh = false, CancellationToken ct = default)
    {
        var revision = Volatile.Read(ref _libraryRevision);
        if (!forceRefresh)
        {
            var cached = _strmIds;
            if (cached is not null
                && cached.Revision == revision
                && IsFresh(cached.UtcTicks, DateTime.UtcNow.Ticks, StrmListCacheTtl))
            {
                return cached.ItemIds;
            }

            if (cached is not null)
            {
                Interlocked.CompareExchange(ref _strmIds, null, cached);
            }
        }
        else
        {
            _strmIds = null;
        }

        // Snapshot IDs first: offset paging can skip items during concurrent imports.
        ct.ThrowIfCancellationRequested();
        var ids = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            MediaTypes = new[] { MediaType.Video },
            Recursive = true
        });
        var strmIds = new List<Guid>();
        foreach (var batch in ids.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var videos = _libraryManager.GetItemList(new InternalItemsQuery
            {
                ItemIds = batch,
                Recursive = true,
                MediaTypes = new[] { MediaType.Video }
            });
            foreach (var video in videos)
            {
                if (StrmItem.IsStrm(video))
                {
                    strmIds.Add(video.Id);
                }
            }
        }

        var result = strmIds.ToArray();
        TryCacheStrmIds(result, revision);
        return result;
    }

    public IReadOnlyList<Guid> GetProbeTargetIds(bool incremental, CancellationToken ct = default)
    {
        var revision = Volatile.Read(ref _libraryRevision);
        _strmIds = null;

        ct.ThrowIfCancellationRequested();
        var ids = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            MediaTypes = new[] { MediaType.Video },
            Recursive = true
        });
        var allStrmIds = new List<Guid>();
        var targetIds = incremental ? new List<Guid>() : null;
        foreach (var batch in ids.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var videos = _libraryManager.GetItemList(new InternalItemsQuery
            {
                ItemIds = batch,
                Recursive = true,
                MediaTypes = new[] { MediaType.Video }
            });
            foreach (var video in videos)
            {
                if (!StrmItem.IsStrm(video))
                {
                    continue;
                }

                allStrmIds.Add(video.Id);
                if (targetIds is not null
                    && (!StrmItem.HasStreamInfo(video) || RemoteSizeService.IsRemoteSizeMissing(video)))
                {
                    targetIds.Add(video.Id);
                }
            }
        }

        var allResult = allStrmIds.ToArray();
        TryCacheStrmIds(allResult, revision);
        return targetIds is not null ? targetIds.ToArray() : allResult;
    }

    internal static bool IsFresh(long utcTicks, long nowTicks, TimeSpan ttl)
    {
        var age = nowTicks - utcTicks;
        return age >= 0 && age < ttl.Ticks;
    }

    internal SummarySnapshot ComputeSummary()
    {
        lock (_summaryLock)
        {
            var revision = Volatile.Read(ref _libraryRevision);
            var cached = _strmIds;
            var useCachedIds = cached is not null
                               && cached.Revision == revision
                               && IsFresh(cached.UtcTicks, DateTime.UtcNow.Ticks, StrmListCacheTtl);
            if (!useCachedIds && cached is not null)
            {
                Interlocked.CompareExchange(ref _strmIds, null, cached);
            }

            var sourceIds = useCachedIds
                ? cached!.ItemIds
                : _libraryManager.GetItemIds(new InternalItemsQuery
                {
                    MediaTypes = new[] { MediaType.Video },
                    Recursive = true
                });

            var collectedStrmIds = useCachedIds ? null : new List<Guid>();
            var total = 0;
            var probed = 0;
            var sizeMissing = 0;

            foreach (var batch in sourceIds.Chunk(BatchSize))
            {
                var videos = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    ItemIds = batch,
                    Recursive = true,
                    MediaTypes = new[] { MediaType.Video }
                });

                foreach (var item in videos)
                {
                    if (!StrmItem.IsStrm(item))
                    {
                        continue;
                    }

                    total++;
                    collectedStrmIds?.Add(item.Id);

                    if (StrmItem.HasStreamInfo(item))
                    {
                        probed++;
                    }

                    if (RemoteSizeService.IsRemoteSizeMissing(item))
                    {
                        sizeMissing++;
                    }
                }
            }

            if (collectedStrmIds is not null)
            {
                TryCacheStrmIds(collectedStrmIds.ToArray(), revision);
            }

            var snapshot = new SummarySnapshot(
                total,
                probed,
                total - probed,
                sizeMissing,
                DateTime.UtcNow.Ticks);

            _summaryCache = snapshot;
            return snapshot;
        }
    }

    private void TryCacheStrmIds(Guid[] itemIds, int revision)
    {
        if (Volatile.Read(ref _libraryRevision) == revision)
        {
            _strmIds = new StrmIdSnapshot(itemIds, DateTime.UtcNow.Ticks, revision);
        }
    }

    private sealed record StrmIdSnapshot(Guid[] ItemIds, long UtcTicks, int Revision);

    internal sealed record SummarySnapshot(int Total, int Probed, int Unprobed, int SizeMissing, long UtcTicks)
    {
        public (int Total, int Probed, int Unprobed, int SizeMissing) ToTuple()
            => (Total, Probed, Unprobed, SizeMissing);
    }
}
