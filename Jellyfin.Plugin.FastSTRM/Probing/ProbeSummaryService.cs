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
    private static readonly TimeSpan SummaryCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StrmListCacheTtl = TimeSpan.FromMinutes(5);

    private readonly ILibraryManager _libraryManager;
    private readonly ILogger _logger;
    private readonly object _summaryLock = new();

    private volatile SummarySnapshot? _summaryCache;
    private volatile StrmItemSnapshot? _strmItems;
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
        => Interlocked.Increment(ref _libraryRevision);

    public IReadOnlyList<BaseItem> GetStrmItems(bool forceRefresh = false, CancellationToken ct = default)
    {
        var revision = Volatile.Read(ref _libraryRevision);
        if (!forceRefresh)
        {
            var cached = _strmItems;
            if (cached is not null
                && cached.Revision == revision
                && IsFresh(cached.UtcTicks, DateTime.UtcNow.Ticks, StrmListCacheTtl))
            {
                return cached.Items;
            }
        }

        // Snapshot IDs first: offset paging can skip items during concurrent imports.
        ct.ThrowIfCancellationRequested();
        var ids = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            MediaTypes = new[] { MediaType.Video },
            Recursive = true
        });
        var items = new List<BaseItem>();
        foreach (var batch in ids.Chunk(512))
        {
            ct.ThrowIfCancellationRequested();
            var videos = _libraryManager.GetItemList(new InternalItemsQuery
            {
                ItemIds = batch,
                Recursive = true,
                MediaTypes = new[] { MediaType.Video }
            });
            items.AddRange(videos.Where(StrmItem.IsStrm));
        }

        _strmItems = new StrmItemSnapshot(items, DateTime.UtcNow.Ticks, revision);
        return items;
    }

    internal static bool IsFresh(long utcTicks, long nowTicks, TimeSpan ttl)
    {
        var age = nowTicks - utcTicks;
        return age >= 0 && age < ttl.Ticks;
    }

    private SummarySnapshot ComputeSummary()
    {
        lock (_summaryLock)
        {
            var items = GetStrmItems();
            var probed = 0;
            var sizeMissing = 0;

            foreach (var item in items)
            {
                if (StrmItem.HasStreamInfo(item))
                {
                    probed++;
                }

                if (RemoteSizeService.IsRemoteSizeMissing(item))
                {
                    sizeMissing++;
                }
            }

            var snapshot = new SummarySnapshot(
                items.Count,
                probed,
                items.Count - probed,
                sizeMissing,
                DateTime.UtcNow.Ticks);

            _summaryCache = snapshot;
            return snapshot;
        }
    }

    private sealed record StrmItemSnapshot(IReadOnlyList<BaseItem> Items, long UtcTicks, int Revision);

    private sealed record SummarySnapshot(int Total, int Probed, int Unprobed, int SizeMissing, long UtcTicks)
    {
        public (int Total, int Probed, int Unprobed, int SizeMissing) ToTuple()
            => (Total, Probed, Unprobed, SizeMissing);
    }
}
