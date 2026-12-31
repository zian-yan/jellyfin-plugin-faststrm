using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Probing;
using Jellyfin.Data.Events;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public class AutoProbeSchedulingTests
{
    [Theory]
    [InlineData("RefreshLibrary", "Scan Media Library", "Library")]
    [InlineData("refreshlibrary", null, null)]
    [InlineData("custom-key", "Scan Media Library", "Library")]
    [InlineData("custom-key", "刷新媒体库", "Library")]
    public void RecognizesMediaLibraryRefreshTask(string key, string? name, string? category)
    {
        Assert.True(ProbeService.IsMediaLibraryRefreshTask(key, name, category));
    }

    [Theory]
    [InlineData("FastSTRM.IntroOutro.Fetch", "获取片头与片尾", "FastSTRM")]
    [InlineData("CleanupCollectionFolders", "Clean Up Collections", "Library")]
    [InlineData("RefreshPeople", "Refresh People", "Library")]
    [InlineData("custom-key", "Scan Media Library", "Other")]
    public void IgnoresUnrelatedScheduledTasks(string key, string? name, string? category)
    {
        Assert.False(ProbeService.IsMediaLibraryRefreshTask(key, name, category));
    }

    [Fact]
    public async Task BlocksAutoProbeWhileLibraryScanIsRunning_ThenRunsAfterQuietDelay()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(80),
            busyPollInterval: TimeSpan.FromMilliseconds(15),
            refreshStaleTimeout: TimeSpan.FromSeconds(5),
            unrefreshedRetryDelay: TimeSpan.FromSeconds(5),
            unrefreshedMaxWait: TimeSpan.FromSeconds(10));

        try
        {
            harness.Library.IsScanRunning = true;
            var item = CreateScrapedItem("scan-blocked");
            harness.Library.Items[item.Id] = item;

            harness.Start();
            harness.Library.RaiseItemAdded(item);

            await Task.Delay(180);
            Assert.Empty(harness.ProbedItems);

            var released = Stopwatch.StartNew();
            harness.Library.IsScanRunning = false;

            var probed = await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(3));
            released.Stop();

            Assert.Equal(item.Id, probed.Id);
            Assert.True(
                released.Elapsed >= TimeSpan.FromMilliseconds(50),
                $"Expected auto-probe to wait the quiet delay after scan completion, but elapsed was {released.Elapsed.TotalMilliseconds:F0}ms.");
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    [Fact]
    public async Task BlocksAutoProbeWhileProviderRefreshQueueIsNonEmpty_ThenRunsAfterQuietDelay()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(80),
            busyPollInterval: TimeSpan.FromMilliseconds(15),
            refreshStaleTimeout: TimeSpan.FromSeconds(5),
            unrefreshedRetryDelay: TimeSpan.FromSeconds(5),
            unrefreshedMaxWait: TimeSpan.FromSeconds(10));

        try
        {
            var pendingId = Guid.NewGuid();
            harness.Provider.RefreshQueueIds.Add(pendingId);
            var item = CreateScrapedItem("queue-blocked");
            harness.Library.Items[item.Id] = item;

            harness.Start();
            harness.Library.RaiseItemAdded(item);

            await Task.Delay(180);
            Assert.Empty(harness.ProbedItems);

            var released = Stopwatch.StartNew();
            harness.Provider.RefreshQueueIds.Clear();

            var probed = await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(3));
            released.Stop();

            Assert.Equal(item.Id, probed.Id);
            Assert.True(
                released.Elapsed >= TimeSpan.FromMilliseconds(50),
                $"Expected auto-probe to wait the quiet delay after refresh queue drained, but elapsed was {released.Elapsed.TotalMilliseconds:F0}ms.");
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    [Fact]
    public async Task RefreshProgressKeepsActiveRefreshAliveBeyondStaleTimeout()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(40),
            busyPollInterval: TimeSpan.FromMilliseconds(15),
            refreshStaleTimeout: TimeSpan.FromMilliseconds(100),
            unrefreshedRetryDelay: TimeSpan.FromSeconds(5),
            unrefreshedMaxWait: TimeSpan.FromSeconds(10));

        try
        {
            var folder = new Folder { Id = Guid.NewGuid(), Name = "Shows" };
            var item = CreateScrapedItem("progress-heartbeat");
            harness.Library.Items[item.Id] = item;

            harness.Start();
            harness.Provider.RaiseRefreshStarted(folder);
            harness.Library.RaiseItemAdded(item);

            for (var step = 1; step <= 7; step++)
            {
                await Task.Delay(35);
                harness.Provider.RaiseRefreshProgress(folder, step * 10);
            }

            Assert.Empty(harness.ProbedItems);

            harness.Provider.RaiseRefreshCompleted(folder);
            var probed = await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(item.Id, probed.Id);
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    [Fact]
    public async Task UnrefreshedItemIsDeferredWithoutBlockingScrapedItem_AndWakesEarlyOnItemUpdated()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(30),
            busyPollInterval: TimeSpan.FromMilliseconds(15),
            refreshStaleTimeout: TimeSpan.FromSeconds(5),
            unrefreshedRetryDelay: TimeSpan.FromSeconds(10),
            unrefreshedMaxWait: TimeSpan.FromSeconds(30));

        try
        {
            var unrefreshed = CreateUnrefreshedItem("ep01");
            var scraped = CreateScrapedItem("ep02");
            harness.Library.Items[unrefreshed.Id] = unrefreshed;
            harness.Library.Items[scraped.Id] = scraped;

            harness.Start();
            harness.Library.RaiseItemAdded(unrefreshed);
            harness.Library.RaiseItemAdded(scraped);

            var firstProbed = await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(scraped.Id, firstProbed.Id);

            await Task.Delay(120);
            Assert.Single(harness.ProbedItems);

            var refreshedReplacement = new Episode
            {
                Id = unrefreshed.Id,
                Path = unrefreshed.Path,
                Name = "第一集：已刮削",
                Size = unrefreshed.Size,
                DateLastRefreshed = DateTime.UtcNow
            };
            harness.Library.Items[unrefreshed.Id] = refreshedReplacement;
            harness.Library.RaiseItemUpdated(refreshedReplacement, ItemUpdateType.MetadataDownload);

            var secondProbed = await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(3));
            Assert.Same(refreshedReplacement, secondProbed);
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    [Fact]
    public async Task UnrefreshedItemEventuallyProbesAfterMaxWait()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(20),
            busyPollInterval: TimeSpan.FromMilliseconds(10),
            refreshStaleTimeout: TimeSpan.FromSeconds(5),
            unrefreshedRetryDelay: TimeSpan.FromMilliseconds(35),
            unrefreshedMaxWait: TimeSpan.FromMilliseconds(140));

        try
        {
            var unrefreshed = CreateUnrefreshedItem("offline-fallback");
            harness.Library.Items[unrefreshed.Id] = unrefreshed;

            var started = Stopwatch.StartNew();
            harness.Start();
            harness.Library.RaiseItemAdded(unrefreshed);

            await Task.Delay(70);
            Assert.Empty(harness.ProbedItems);

            var probed = await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(3));
            started.Stop();

            Assert.Equal(unrefreshed.Id, probed.Id);
            Assert.True(
                started.Elapsed >= TimeSpan.FromMilliseconds(110),
                $"Expected unrefreshed fallback wait before probing, but elapsed was {started.Elapsed.TotalMilliseconds:F0}ms.");
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    private static Episode CreateScrapedItem(string name)
        => new()
        {
            Id = Guid.NewGuid(),
            Path = $"/media/show/{name}.strm",
            Name = name,
            Size = 64,
            DateLastRefreshed = DateTime.UtcNow
        };

    private static Episode CreateUnrefreshedItem(string name)
        => new()
        {
            Id = Guid.NewGuid(),
            Path = $"/media/show/{name}.strm",
            Name = name,
            Size = 64,
            DateLastRefreshed = DateTime.MinValue
        };

    [Fact]
    public async Task ItemUpdatedAroundDequeueAndCompletion_LeavesNoResidualQueuedIds()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(20),
            busyPollInterval: TimeSpan.FromMilliseconds(10),
            refreshStaleTimeout: TimeSpan.FromSeconds(5),
            unrefreshedRetryDelay: TimeSpan.FromSeconds(5),
            unrefreshedMaxWait: TimeSpan.FromSeconds(10));

        try
        {
            harness.Start();

            var items = new List<Episode>();
            for (var index = 0; index < 24; index++)
            {
                var item = CreateScrapedItem($"race-{index}");
                items.Add(item);
                harness.Library.Items[item.Id] = item;
            }

            using var stormCts = new CancellationTokenSource();
            var updateStorm = Task.Run(() =>
            {
                while (!stormCts.IsCancellationRequested)
                {
                    foreach (var item in items)
                    {
                        harness.Library.RaiseItemUpdated(item, ItemUpdateType.MetadataImport);
                    }
                }
            });

            foreach (var item in items)
            {
                harness.Library.RaiseItemAdded(item);
            }

            for (var index = 0; index < items.Count; index++)
            {
                await harness.WaitForNextProbeAsync(TimeSpan.FromSeconds(5));
            }

            stormCts.Cancel();
            await updateStorm;

            // Post-completion updates for processed or unknown items must never insert residual keys.
            foreach (var item in items)
            {
                harness.Library.RaiseItemUpdated(item, ItemUpdateType.MetadataImport);
            }

            harness.Library.RaiseItemUpdated(CreateScrapedItem("never-queued"), ItemUpdateType.MetadataImport);

            var deadline = Stopwatch.StartNew();
            while (harness.QueuedItemCount != 0 && deadline.Elapsed < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(10);
            }

            Assert.Equal(0, harness.QueuedItemCount);
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeWhileWorkerWaiting_CleanlyDisposesSignalWithoutFaulting()
    {
        var harness = new SchedulerHarness(
            quietDelay: TimeSpan.FromMilliseconds(50),
            busyPollInterval: TimeSpan.FromMilliseconds(15),
            refreshStaleTimeout: TimeSpan.FromSeconds(5),
            unrefreshedRetryDelay: TimeSpan.FromSeconds(5),
            unrefreshedMaxWait: TimeSpan.FromSeconds(10));

        harness.Start();
        await Task.Delay(30);

        var worker = harness.Scheduler.WorkerTask;
        Assert.NotNull(worker);

        harness.Scheduler.Dispose();
        harness.Scheduler.Dispose();

        await worker!.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(TaskStatus.RanToCompletion, worker.Status);

        var signalField = typeof(AutoProbeQueueScheduler).GetField(
            "_autoProbeSignal",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(signalField);
        var signal = (SemaphoreSlim)signalField!.GetValue(harness.Scheduler)!;

        var disposed = false;
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(2))
        {
            try
            {
                signal.Wait(0);
            }
            catch (ObjectDisposedException)
            {
                disposed = true;
                break;
            }

            await Task.Delay(10);
        }

        Assert.True(disposed, "Expected _autoProbeSignal to be disposed after worker exit.");
    }

    private sealed class SchedulerHarness : IAsyncDisposable
    {
        private readonly AutoProbeQueueScheduler _scheduler;
        private readonly ConcurrentQueue<BaseItem> _probedQueue = new();
        private readonly SemaphoreSlim _probeSignal = new(0);

        public SchedulerHarness(
            TimeSpan quietDelay,
            TimeSpan busyPollInterval,
            TimeSpan refreshStaleTimeout,
            TimeSpan unrefreshedRetryDelay,
            TimeSpan unrefreshedMaxWait)
        {
            var libraryProxy = DispatchProxy.Create<ILibraryManager, FakeLibraryManagerProxy>();
            Library = (FakeLibraryManagerProxy)(object)libraryProxy;

            var providerProxy = DispatchProxy.Create<IProviderManager, FakeProviderManagerProxy>();
            Provider = (FakeProviderManagerProxy)(object)providerProxy;

            var taskProxy = DispatchProxy.Create<ITaskManager, FakeTaskManagerProxy>();

            _scheduler = new AutoProbeQueueScheduler(
                libraryProxy,
                providerProxy,
                taskProxy,
                NullLogger.Instance,
                (item, _, _) =>
                {
                    ProbedItems.Add(item);
                    _probedQueue.Enqueue(item);
                    _probeSignal.Release();
                    return Task.CompletedTask;
                },
                quietDelay,
                busyPollInterval,
                refreshStaleTimeout,
                unrefreshedRetryDelay,
                unrefreshedMaxWait,
                isAutoProbeEnabled: () => true);
        }

        public FakeLibraryManagerProxy Library { get; }

        public FakeProviderManagerProxy Provider { get; }

        public AutoProbeQueueScheduler Scheduler => _scheduler;

        public int QueuedItemCount => _scheduler.QueuedItemCount;

        public List<BaseItem> ProbedItems { get; } = new();

        public void Start() => _scheduler.Start();

        public async Task<BaseItem> WaitForNextProbeAsync(TimeSpan timeout)
        {
            var acquired = await _probeSignal.WaitAsync(timeout);
            Assert.True(acquired, $"Timed out after {timeout.TotalMilliseconds:F0}ms waiting for auto-probe.");
            Assert.True(_probedQueue.TryDequeue(out var item));
            return item!;
        }

        public async ValueTask DisposeAsync()
        {
            _scheduler.Stop();
            if (_scheduler.WorkerTask is { } worker)
            {
                try
                {
                    await worker.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch
                {
                }
            }

            _scheduler.Dispose();
            _probeSignal.Dispose();
        }
    }

    public class FakeLibraryManagerProxy : DispatchProxy
    {
        private EventHandler<ItemChangeEventArgs>? _itemAdded;
        private EventHandler<ItemChangeEventArgs>? _itemUpdated;

        public ConcurrentDictionary<Guid, BaseItem> Items { get; } = new();

        public volatile bool IsScanRunning;

        public void RaiseItemAdded(BaseItem item)
            => _itemAdded?.Invoke(this, new ItemChangeEventArgs { Item = item });

        public void RaiseItemUpdated(BaseItem item, ItemUpdateType updateReason)
            => _itemUpdated?.Invoke(this, new ItemChangeEventArgs { Item = item, UpdateReason = updateReason });

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "add_ItemAdded":
                    _itemAdded += (EventHandler<ItemChangeEventArgs>)args![0]!;
                    return null;
                case "remove_ItemAdded":
                    _itemAdded -= (EventHandler<ItemChangeEventArgs>)args![0]!;
                    return null;
                case "add_ItemUpdated":
                    _itemUpdated += (EventHandler<ItemChangeEventArgs>)args![0]!;
                    return null;
                case "remove_ItemUpdated":
                    _itemUpdated -= (EventHandler<ItemChangeEventArgs>)args![0]!;
                    return null;
                case "get_IsScanRunning":
                    return IsScanRunning;
                case nameof(ILibraryManager.GetItemById):
                    if (args is [Guid id])
                    {
                        return Items.TryGetValue(id, out var item) ? item : null;
                    }

                    return null;
                default:
                    return targetMethod is not null
                           && targetMethod.ReturnType != typeof(void)
                           && targetMethod.ReturnType.IsValueType
                        ? Activator.CreateInstance(targetMethod.ReturnType)
                        : null;
            }
        }
    }

    public class FakeProviderManagerProxy : DispatchProxy
    {
        private EventHandler<GenericEventArgs<BaseItem>>? _refreshStarted;
        private EventHandler<GenericEventArgs<Tuple<BaseItem, double>>>? _refreshProgress;
        private EventHandler<GenericEventArgs<BaseItem>>? _refreshCompleted;

        public HashSet<Guid> RefreshQueueIds { get; } = new();

        public void RaiseRefreshStarted(BaseItem item)
            => _refreshStarted?.Invoke(this, new GenericEventArgs<BaseItem>(item));

        public void RaiseRefreshProgress(BaseItem item, double progress)
            => _refreshProgress?.Invoke(this, new GenericEventArgs<Tuple<BaseItem, double>>(Tuple.Create(item, progress)));

        public void RaiseRefreshCompleted(BaseItem item)
            => _refreshCompleted?.Invoke(this, new GenericEventArgs<BaseItem>(item));

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "add_RefreshStarted":
                    _refreshStarted += (EventHandler<GenericEventArgs<BaseItem>>)args![0]!;
                    return null;
                case "remove_RefreshStarted":
                    _refreshStarted -= (EventHandler<GenericEventArgs<BaseItem>>)args![0]!;
                    return null;
                case "add_RefreshProgress":
                    _refreshProgress += (EventHandler<GenericEventArgs<Tuple<BaseItem, double>>>)args![0]!;
                    return null;
                case "remove_RefreshProgress":
                    _refreshProgress -= (EventHandler<GenericEventArgs<Tuple<BaseItem, double>>>)args![0]!;
                    return null;
                case "add_RefreshCompleted":
                    _refreshCompleted += (EventHandler<GenericEventArgs<BaseItem>>)args![0]!;
                    return null;
                case "remove_RefreshCompleted":
                    _refreshCompleted -= (EventHandler<GenericEventArgs<BaseItem>>)args![0]!;
                    return null;
                case nameof(IProviderManager.GetRefreshQueue):
                    return new HashSet<Guid>(RefreshQueueIds);
                default:
                    return targetMethod is not null
                           && targetMethod.ReturnType != typeof(void)
                           && targetMethod.ReturnType.IsValueType
                        ? Activator.CreateInstance(targetMethod.ReturnType)
                        : null;
            }
        }
    }

    public class FakeTaskManagerProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_ScheduledTasks")
            {
                return Array.Empty<IScheduledTaskWorker>();
            }

            return targetMethod is not null
                   && targetMethod.ReturnType != typeof(void)
                   && targetMethod.ReturnType.IsValueType
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}
