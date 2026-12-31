using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public sealed class ProbeSummaryServiceTests
{
    [Fact]
    public void GetStrmItemIds_CachesUntilLibraryIsInvalidated()
    {
        var strmId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var ids = new[] { strmId, otherId };

        var idQueries = 0;
        var library = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)library).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemIds))
            {
                idQueries++;
                return ids;
            }

            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return new List<BaseItem>
                {
                    new Video { Id = strmId, Path = "/media/episode.strm", Name = "episode" },
                    new Video { Id = otherId, Path = "/media/movie.mkv", Name = "movie" }
                };
            }

            return null;
        };

        var service = new ProbeSummaryService(library, NullLogger.Instance);

        var first = service.GetStrmItemIds();
        Assert.Single(first);
        Assert.Equal(strmId, first[0]);
        Assert.Equal(1, idQueries);

        var cached = service.GetStrmItemIds();
        Assert.Single(cached);
        Assert.Equal(strmId, cached[0]);
        Assert.Equal(1, idQueries);

        service.Invalidate();
        var refreshed = service.GetStrmItemIds();
        Assert.Single(refreshed);
        Assert.Equal(strmId, refreshed[0]);
        Assert.Equal(2, idQueries);
    }

    [Fact]
    public void ComputeSummaryAndGetProbeTargetIds_DoNotRetainBaseItemReferences()
    {
        var probedId = Guid.NewGuid();
        var unprobedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var ids = new[] { probedId, unprobedId, otherId };
        var trackedItems = new List<WeakReference<BaseItem>>();

        var library = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)library).Handler = (method, _) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemIds))
            {
                return ids;
            }

            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return CreateTransientVideos(probedId, unprobedId, otherId, trackedItems);
            }

            return null;
        };

        var service = new ProbeSummaryService(library, NullLogger.Instance);
        RunSummaryAndTargetScan(service, unprobedId);

        Assert.NotEmpty(trackedItems);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        foreach (var weakItem in trackedItems)
        {
            Assert.False(weakItem.TryGetTarget(out _));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<BaseItem> CreateTransientVideos(
        Guid probedId,
        Guid unprobedId,
        Guid otherId,
        List<WeakReference<BaseItem>> trackedItems)
    {
        var probed = new Video
        {
            Id = probedId,
            Path = "/media/probed.strm",
            Name = "probed",
            RunTimeTicks = 1_000_000_000,
            Size = 4_000_000_000
        };
        var unprobed = new Video
        {
            Id = unprobedId,
            Path = "/media/unprobed.strm",
            Name = "unprobed",
            Size = 64
        };
        var other = new Video
        {
            Id = otherId,
            Path = "/media/movie.mkv",
            Name = "movie",
            RunTimeTicks = 1_000_000_000,
            Size = 4_000_000_000
        };

        trackedItems.Add(new WeakReference<BaseItem>(probed));
        trackedItems.Add(new WeakReference<BaseItem>(unprobed));
        trackedItems.Add(new WeakReference<BaseItem>(other));

        return new List<BaseItem> { probed, unprobed, other };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunSummaryAndTargetScan(ProbeSummaryService service, Guid expectedTargetId)
    {
        var summary = service.ComputeSummary();
        Assert.Equal(2, summary.Total);
        Assert.Equal(1, summary.Probed);
        Assert.Equal(1, summary.Unprobed);
        Assert.Equal(1, summary.SizeMissing);

        var targets = service.GetProbeTargetIds(incremental: true);
        Assert.Single(targets);
        Assert.Equal(expectedTargetId, targets[0]);
    }

    public class FakeLibraryManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }
}
