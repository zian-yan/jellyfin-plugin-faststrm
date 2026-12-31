using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using Jellyfin.Data.Events;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

/// <summary>
/// Debounces Jellyfin library and provider refresh activity and runs auto-probes for newly added
/// .strm items once the library settles.
/// </summary>
internal sealed class AutoProbeQueueScheduler : IDisposable
{
    private const byte QueuedState = 0;

    private const byte WokenState = 1;

    private static readonly TimeSpan AutoProbeQuietDelay = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan AutoProbeBusyPollInterval = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan AutoProbeRefreshStaleTimeout = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan AutoProbeUnrefreshedRetryDelay = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan AutoProbeUnrefreshedMaxWait = TimeSpan.FromMinutes(10);

    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ITaskManager _taskManager;
    private readonly ILogger _logger;
    private readonly Func<BaseItem, bool, CancellationToken, Task> _runAutoProbe;
    private readonly TimeSpan _quietDelay;
    private readonly TimeSpan _busyPollInterval;
    private readonly TimeSpan _refreshStaleTimeout;
    private readonly TimeSpan _unrefreshedRetryDelay;
    private readonly TimeSpan _unrefreshedMaxWait;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<bool> _isAutoProbeEnabled;

    private readonly SemaphoreSlim _autoProbeSignal = new(0, 1);
    private readonly ConcurrentDictionary<Guid, byte> _queuedAutoProbeIds = new();
    private CancellationTokenSource? _shutdownCts;
    private ConcurrentQueue<AutoProbeQueueItem>? _autoProbeQueue;
    private Task? _workerTask;
    private int _activeProviderRefreshes;
    private long _lastProviderRefreshEventUtcTicks;
    private long _lastAutoProbeActivityUtcTicks;
    private volatile bool _stopping;
    private int _disposed;

    public AutoProbeQueueScheduler(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ITaskManager taskManager,
        ILogger logger,
        Func<BaseItem, bool, CancellationToken, Task> runAutoProbe)
        : this(
            libraryManager,
            providerManager,
            taskManager,
            logger,
            runAutoProbe,
            AutoProbeQuietDelay,
            AutoProbeBusyPollInterval,
            AutoProbeRefreshStaleTimeout,
            AutoProbeUnrefreshedRetryDelay,
            AutoProbeUnrefreshedMaxWait)
    {
    }

    internal AutoProbeQueueScheduler(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ITaskManager taskManager,
        ILogger logger,
        Func<BaseItem, bool, CancellationToken, Task> runAutoProbe,
        TimeSpan quietDelay,
        TimeSpan busyPollInterval,
        TimeSpan refreshStaleTimeout,
        TimeSpan unrefreshedRetryDelay,
        TimeSpan unrefreshedMaxWait,
        Func<DateTime>? utcNow = null,
        Func<bool>? isAutoProbeEnabled = null)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _taskManager = taskManager;
        _logger = logger;
        _runAutoProbe = runAutoProbe;
        _quietDelay = quietDelay;
        _busyPollInterval = busyPollInterval;
        _refreshStaleTimeout = refreshStaleTimeout;
        _unrefreshedRetryDelay = unrefreshedRetryDelay;
        _unrefreshedMaxWait = unrefreshedMaxWait;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _isAutoProbeEnabled = isAutoProbeEnabled ?? ProbeService.IsAutoProbeEnabled;
    }

    public Task? WorkerTask => _workerTask;

    public CancellationToken ShutdownToken => _shutdownCts?.Token ?? CancellationToken.None;

    internal int QueuedItemCount => _queuedAutoProbeIds.Count;

    public void Start()
    {
        _stopping = false;

        var previousCts = Interlocked.Exchange(ref _shutdownCts, null);
        CancelQuietly(previousCts, "FastSTRM: Stopping previous auto-probe worker");
        previousCts?.Dispose();
        var shutdownCts = new CancellationTokenSource();
        _shutdownCts = shutdownCts;
        var queue = new ConcurrentQueue<AutoProbeQueueItem>();
        _autoProbeQueue = queue;
        Interlocked.Exchange(ref _activeProviderRefreshes, 0);
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, 0);
        Interlocked.Exchange(ref _lastAutoProbeActivityUtcTicks, 0);

        _libraryManager.ItemAdded -= OnItemAdded;
        _libraryManager.ItemUpdated -= OnItemUpdated;
        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshStarted += OnProviderRefreshStarted;
        _providerManager.RefreshProgress -= OnProviderRefreshProgress;
        _providerManager.RefreshProgress += OnProviderRefreshProgress;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _providerManager.RefreshCompleted += OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;
        _taskManager.TaskCompleted += OnTaskCompleted;
        _libraryManager.ItemUpdated += OnItemUpdated;
        _libraryManager.ItemAdded += OnItemAdded;

        _workerTask = Task.Run(() => RunAutoProbeWorkerAsync(queue, shutdownCts.Token), CancellationToken.None);
    }

    public void Stop()
    {
        _stopping = true;
        _autoProbeQueue = null;

        Unsubscribe();

        CancelQuietly(_shutdownCts, "FastSTRM: Error while cancelling pending background probes");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopping = true;
        _autoProbeQueue = null;

        Unsubscribe();

        var shutdownCts = Interlocked.Exchange(ref _shutdownCts, null);
        CancelQuietly(shutdownCts, "FastSTRM: Error while cancelling pending background probes");

        var workerTask = _workerTask;
        if (workerTask is null || workerTask.IsCompleted)
        {
            shutdownCts?.Dispose();
            _autoProbeSignal.Dispose();
            return;
        }

        _ = workerTask.ContinueWith(
            _ =>
            {
                shutdownCts?.Dispose();
                _autoProbeSignal.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void Unsubscribe()
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _libraryManager.ItemUpdated -= OnItemUpdated;
        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshProgress -= OnProviderRefreshProgress;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (_stopping)
        {
            return;
        }

        var autoProbeEnabled = _isAutoProbeEnabled();
        if (!ProbeService.IsAutoProbeCandidate(e.Item, autoProbeEnabled, out _))
        {
            return;
        }

        TryEnqueueAutoProbe(e.Item!.Id);
    }

    private void OnItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        if (_stopping || e.Item is null)
        {
            return;
        }

        var item = e.Item;
        var wokeQueuedItem = false;
        if (item.Id != Guid.Empty
            && item.DateLastRefreshed > DateTime.MinValue
            && TryMarkQueuedItemWoken(item.Id))
        {
            wokeQueuedItem = true;
        }

        if (e.UpdateReason >= ItemUpdateType.ImageUpdate)
        {
            TouchAutoProbeActivity();
            if (wokeQueuedItem || _autoProbeQueue is { IsEmpty: false })
            {
                SignalAutoProbeWorker();
            }

            return;
        }

        if (wokeQueuedItem)
        {
            SignalAutoProbeWorker();
        }
    }

    private void TryEnqueueAutoProbe(
        Guid itemId,
        HashSet<Guid>? discoveredIds = null,
        Queue<AutoProbeQueueItem>? currentBatch = null)
    {
        var queue = _autoProbeQueue;
        if (_stopping || queue is null || !_queuedAutoProbeIds.TryAdd(itemId, QueuedState))
        {
            return;
        }

        if (discoveredIds is null)
        {
            TouchAutoProbeActivity();
        }

        var queued = new AutoProbeQueueItem(itemId, discoveredIds, _utcNow().Ticks, NotBeforeUtcTicks: 0);
        if (currentBatch is not null)
        {
            currentBatch.Enqueue(queued);
            return;
        }

        queue.Enqueue(queued);
        if (_stopping || !ReferenceEquals(_autoProbeQueue, queue))
        {
            _queuedAutoProbeIds.TryRemove(itemId, out _);
            return;
        }

        SignalAutoProbeWorker();
    }

    private void OnProviderRefreshStarted(object? sender, GenericEventArgs<BaseItem> e)
    {
        // Record the event before publishing the active count so a fresh refresh is never treated as stale.
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, _utcNow().Ticks);
        Interlocked.Increment(ref _activeProviderRefreshes);
        TouchAutoProbeActivity();
        SignalAutoProbeWorker();
    }

    private void OnProviderRefreshProgress(object? sender, GenericEventArgs<Tuple<BaseItem, double>> e)
    {
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, _utcNow().Ticks);
        TouchAutoProbeActivity();
        if (_autoProbeQueue is { IsEmpty: false })
        {
            SignalAutoProbeWorker();
        }
    }

    private void OnProviderRefreshCompleted(object? sender, GenericEventArgs<BaseItem> e)
    {
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, _utcNow().Ticks);
        DecrementActiveProviderRefreshes();
        TouchAutoProbeActivity();
        SignalAutoProbeWorker();
    }

    private void OnTaskCompleted(object? sender, TaskCompletionEventArgs e)
    {
        if (e.Task is null || !ProbeService.IsMediaLibraryRefreshTask(e.Task))
        {
            return;
        }

        TouchAutoProbeActivity();
        SignalAutoProbeWorker();
    }

    private async Task RunAutoProbeWorkerAsync(
        ConcurrentQueue<AutoProbeQueueItem> queue,
        CancellationToken ct)
    {
        var batch = new Queue<AutoProbeQueueItem>();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (queue.IsEmpty)
                {
                    await _autoProbeSignal.WaitAsync(ct).ConfigureAwait(false);
                    continue;
                }

                if (!_isAutoProbeEnabled())
                {
                    ReleaseAutoProbeQueue(queue, batch);
                    continue;
                }

                var wait = GetAutoProbeWaitTime();
                if (wait > TimeSpan.Zero)
                {
                    await WaitForAutoProbeSignalOrDelayAsync(wait, ct).ConfigureAwait(false);
                    continue;
                }

                var deferredWait = DrainReadyAutoProbeQueue(queue, batch);
                if (batch.Count == 0)
                {
                    if (deferredWait > TimeSpan.Zero)
                    {
                        await WaitForAutoProbeSignalOrDelayAsync(deferredWait, ct).ConfigureAwait(false);
                    }

                    continue;
                }

                var batchLogged = false;
                while (batch.Count > 0)
                {
                    if (IsAutoProbeBusy())
                    {
                        TouchAutoProbeActivity();
                        // Library activity resumed mid-batch; requeue the rest and wait for it to settle again.
                        while (batch.Count > 0)
                        {
                            queue.Enqueue(batch.Dequeue());
                        }

                        break;
                    }

                    var queued = batch.Dequeue();
                    var requeued = false;
                    try
                    {
                        if (!_isAutoProbeEnabled())
                        {
                            continue;
                        }

                        _queuedAutoProbeIds.TryUpdate(queued.ItemId, QueuedState, WokenState);
                        var item = _libraryManager.GetItemById(queued.ItemId);
                        if (!ProbeService.IsAutoProbeCandidate(item, autoProbeEnabled: true, out var runFullProbe))
                        {
                            continue;
                        }

                        var nowTicks = _utcNow().Ticks;
                        var waitedTicks = nowTicks - queued.FirstQueuedUtcTicks;
                        if (item!.DateLastRefreshed == DateTime.MinValue
                            && waitedTicks < _unrefreshedMaxWait.Ticks)
                        {
                            var remainingWaitTicks = _unrefreshedMaxWait.Ticks - Math.Max(0, waitedTicks);
                            var retryDelayTicks = Math.Min(_unrefreshedRetryDelay.Ticks, Math.Max(1, remainingWaitTicks));
                            queue.Enqueue(queued with { NotBeforeUtcTicks = nowTicks + retryDelayTicks });
                            requeued = true;
                            _logger.LogDebug(
                                "FastSTRM: Deferring auto-probe for {Name} until initial metadata refresh completes",
                                LogSafe.Name(item, LogSafe.MaxLoggedLength));
                            continue;
                        }

                        if (!batchLogged)
                        {
                            batchLogged = true;
                            _logger.LogInformation(
                                "FastSTRM: Library activity settled; processing an auto-probe batch of {Count} item(s)",
                                batch.Count + 1);
                        }

                        EnqueueSiblingStrmVersions(item, queued.DiscoveredIds, batch);

                        await _runAutoProbe(item!, runFullProbe, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "FastSTRM: Auto-probe failed for item {ItemId}", queued.ItemId);
                    }
                    finally
                    {
                        if (!requeued)
                        {
                            _queuedAutoProbeIds.TryRemove(queued.ItemId, out _);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
        finally
        {
            // Release the IDs of entries that were never processed so a later StartAsync can enqueue them again.
            ReleaseAutoProbeQueue(queue, batch);
        }
    }

    private TimeSpan GetAutoProbeWaitTime()
    {
        if (IsAutoProbeBusy())
        {
            TouchAutoProbeActivity();
            return _busyPollInterval;
        }

        var lastActivityTicks = Interlocked.Read(ref _lastAutoProbeActivityUtcTicks);
        if (lastActivityTicks <= 0)
        {
            return TimeSpan.Zero;
        }

        var remaining = new DateTime(lastActivityTicks, DateTimeKind.Utc)
                        + _quietDelay
                        - _utcNow();
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private bool IsAutoProbeBusy()
    {
        if (IsLibraryScanRunning())
        {
            return true;
        }

        var activeRefreshes = Volatile.Read(ref _activeProviderRefreshes);
        if (activeRefreshes > 0)
        {
            if (!IsProviderRefreshStale())
            {
                return true;
            }

            // A missed RefreshCompleted must not block auto-probing forever.
            if (Interlocked.CompareExchange(ref _activeProviderRefreshes, 0, activeRefreshes) != activeRefreshes)
            {
                return true;
            }

            _logger.LogDebug(
                "FastSTRM: Reset the provider refresh counter after {Timeout}s without refresh events",
                (int)_refreshStaleTimeout.TotalSeconds);
        }

        return HasQueuedProviderRefreshes() || IsMediaLibraryRefreshRunning();
    }

    private bool IsProviderRefreshStale()
    {
        var lastTicks = Interlocked.Read(ref _lastProviderRefreshEventUtcTicks);
        return lastTicks <= 0
               || _utcNow().Ticks - lastTicks >= _refreshStaleTimeout.Ticks;
    }

    private bool IsLibraryScanRunning()
    {
        try
        {
            return _libraryManager.IsScanRunning;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to inspect library scan state before auto-probing");
            return false;
        }
    }

    private bool HasQueuedProviderRefreshes()
    {
        try
        {
            var refreshQueue = _providerManager.GetRefreshQueue();
            return refreshQueue is { Count: > 0 };
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to inspect provider refresh queue before auto-probing");
            return false;
        }
    }

    private async Task WaitForAutoProbeSignalOrDelayAsync(TimeSpan delay, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var signalTask = _autoProbeSignal.WaitAsync(linked.Token);
        var delayTask = Task.Delay(delay, linked.Token);
        var completed = await Task.WhenAny(signalTask, delayTask).ConfigureAwait(false);
        linked.Cancel();

        try
        {
            await completed.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
        }

        var other = ReferenceEquals(completed, signalTask) ? delayTask : signalTask;
        try
        {
            await other.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private TimeSpan DrainReadyAutoProbeQueue(
        ConcurrentQueue<AutoProbeQueueItem> queue,
        Queue<AutoProbeQueueItem> batch)
    {
        var nowTicks = _utcNow().Ticks;
        List<AutoProbeQueueItem>? deferred = null;
        var earliestNotBeforeTicks = long.MaxValue;

        while (queue.TryDequeue(out var queued))
        {
            if (queued.NotBeforeUtcTicks > nowTicks
                && !_queuedAutoProbeIds.TryUpdate(queued.ItemId, QueuedState, WokenState))
            {
                deferred ??= new List<AutoProbeQueueItem>();
                deferred.Add(queued);
                if (queued.NotBeforeUtcTicks < earliestNotBeforeTicks)
                {
                    earliestNotBeforeTicks = queued.NotBeforeUtcTicks;
                }

                continue;
            }

            batch.Enqueue(queued with { NotBeforeUtcTicks = 0 });
        }

        if (deferred is not null)
        {
            foreach (var item in deferred)
            {
                queue.Enqueue(item);
            }
        }

        if (batch.Count > 0 || earliestNotBeforeTicks == long.MaxValue)
        {
            return TimeSpan.Zero;
        }

        var waitTicks = earliestNotBeforeTicks - _utcNow().Ticks;
        return waitTicks > 0 ? TimeSpan.FromTicks(waitTicks) : TimeSpan.Zero;
    }

    private void ReleaseAutoProbeQueue(
        ConcurrentQueue<AutoProbeQueueItem> queue,
        Queue<AutoProbeQueueItem> batch)
    {
        while (batch.Count > 0)
        {
            var itemId = batch.Dequeue().ItemId;
            _queuedAutoProbeIds.TryRemove(itemId, out _);
        }

        while (queue.TryDequeue(out var queued))
        {
            _queuedAutoProbeIds.TryRemove(queued.ItemId, out _);
        }
    }

    private bool TryMarkQueuedItemWoken(Guid itemId)
    {
        while (_queuedAutoProbeIds.TryGetValue(itemId, out var state))
        {
            if (state == WokenState)
            {
                return true;
            }

            if (_queuedAutoProbeIds.TryUpdate(itemId, WokenState, state))
            {
                return true;
            }
        }

        return false;
    }

    private void DecrementActiveProviderRefreshes()
    {
        while (true)
        {
            var current = Volatile.Read(ref _activeProviderRefreshes);
            if (current <= 0)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _activeProviderRefreshes, current - 1, current) == current)
            {
                return;
            }
        }
    }

    private bool IsMediaLibraryRefreshRunning()
    {
        try
        {
            var tasks = _taskManager.ScheduledTasks;
            if (tasks is null)
            {
                return false;
            }

            foreach (var task in tasks)
            {
                if (task is null || task.State is not (TaskState.Running or TaskState.Cancelling))
                {
                    continue;
                }

                if (ProbeService.IsMediaLibraryRefreshTask(task))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to inspect scheduled tasks before auto-probing");
        }

        return false;
    }

    private void TouchAutoProbeActivity()
        => Interlocked.Exchange(ref _lastAutoProbeActivityUtcTicks, _utcNow().Ticks);

    private void SignalAutoProbeWorker()
    {
        try
        {
            _autoProbeSignal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void EnqueueSiblingStrmVersions(
        BaseItem item,
        HashSet<Guid>? discoveredIds,
        Queue<AutoProbeQueueItem>? currentBatch = null)
    {
        if (BaseItem.MediaSourceManager is null || item is not Video)
        {
            return;
        }

        var sources = BaseItem.MediaSourceManager.GetStaticMediaSources(item, false);
        if (sources is null || sources.Count <= 1)
        {
            return;
        }

        // Native alternate lists can span several items. Share the discovered IDs across this ItemAdded event.
        discoveredIds ??= new HashSet<Guid> { item.Id };
        foreach (var source in sources)
        {
            if (source.Type == MediaSourceType.Placeholder
                || !Guid.TryParse(source.Id, out var altId)
                || discoveredIds.Contains(altId))
            {
                continue;
            }

            var alt = _libraryManager.GetItemById(altId);
            if (ProbeService.IsAutoProbeCandidate(alt, autoProbeEnabled: true, out _))
            {
                discoveredIds.Add(altId);
                TryEnqueueAutoProbe(altId, discoveredIds, currentBatch);
            }
        }
    }

    private void CancelQuietly(CancellationTokenSource? cts, string logMessage)
    {
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException ex)
        {
            _logger.LogDebug(ex, logMessage);
        }
    }

    private readonly record struct AutoProbeQueueItem(
        Guid ItemId,
        HashSet<Guid>? DiscoveredIds,
        long FirstQueuedUtcTicks,
        long NotBeforeUtcTicks);
}
