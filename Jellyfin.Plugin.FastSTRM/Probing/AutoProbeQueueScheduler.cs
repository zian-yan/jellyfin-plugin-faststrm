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
    private static readonly TimeSpan AutoProbeQuietDelay = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan AutoProbeBusyPollInterval = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan AutoProbeRefreshStaleTimeout = TimeSpan.FromMinutes(5);

    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ITaskManager _taskManager;
    private readonly ILogger _logger;
    private readonly Func<BaseItem, bool, CancellationToken, Task> _runAutoProbe;

    private readonly SemaphoreSlim _autoProbeSignal = new(0, 1);
    private readonly ConcurrentDictionary<Guid, byte> _queuedAutoProbeIds = new();
    private CancellationTokenSource? _shutdownCts;
    private ConcurrentQueue<AutoProbeQueueItem>? _autoProbeQueue;
    private Task? _workerTask;
    private int _activeProviderRefreshes;
    private long _lastProviderRefreshEventUtcTicks;
    private long _lastAutoProbeActivityUtcTicks;
    private volatile bool _stopping;

    public AutoProbeQueueScheduler(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ITaskManager taskManager,
        ILogger logger,
        Func<BaseItem, bool, CancellationToken, Task> runAutoProbe)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _taskManager = taskManager;
        _logger = logger;
        _runAutoProbe = runAutoProbe;
    }

    public Task? WorkerTask => _workerTask;

    public CancellationToken ShutdownToken => _shutdownCts?.Token ?? CancellationToken.None;

    public void Start()
    {
        _stopping = false;

        CancelQuietly(_shutdownCts, "FastSTRM: Stopping previous auto-probe worker");
        _shutdownCts?.Dispose();
        _shutdownCts = new CancellationTokenSource();
        var queue = new ConcurrentQueue<AutoProbeQueueItem>();
        _autoProbeQueue = queue;
        Interlocked.Exchange(ref _activeProviderRefreshes, 0);
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, 0);
        Interlocked.Exchange(ref _lastAutoProbeActivityUtcTicks, 0);

        _libraryManager.ItemAdded -= OnItemAdded;
        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshStarted += OnProviderRefreshStarted;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _providerManager.RefreshCompleted += OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;
        _taskManager.TaskCompleted += OnTaskCompleted;
        _libraryManager.ItemAdded += OnItemAdded;

        _workerTask = Task.Run(() => RunAutoProbeWorkerAsync(queue, _shutdownCts.Token), CancellationToken.None);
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
        _stopping = true;
        _autoProbeQueue = null;

        Unsubscribe();

        CancelQuietly(_shutdownCts, "FastSTRM: Error while cancelling pending background probes");
        _shutdownCts?.Dispose();
    }

    private void Unsubscribe()
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (_stopping)
        {
            return;
        }

        var autoProbeEnabled = Plugin.Instance?.Configuration is { EnableAutoProbe: true };
        if (!ProbeService.IsAutoProbeCandidate(e.Item, autoProbeEnabled, out _))
        {
            return;
        }

        TryEnqueueAutoProbe(e.Item!.Id);
    }

    private void TryEnqueueAutoProbe(
        Guid itemId,
        HashSet<Guid>? discoveredIds = null,
        Queue<AutoProbeQueueItem>? currentBatch = null)
    {
        var queue = _autoProbeQueue;
        if (_stopping || queue is null || !_queuedAutoProbeIds.TryAdd(itemId, 0))
        {
            return;
        }

        if (discoveredIds is null)
        {
            TouchAutoProbeActivity();
        }

        var queued = new AutoProbeQueueItem(itemId, discoveredIds);
        if (currentBatch is not null)
        {
            currentBatch.Enqueue(queued);
            return;
        }

        queue.Enqueue(queued);
        SignalAutoProbeWorker();
    }

    private void OnProviderRefreshStarted(object? sender, GenericEventArgs<BaseItem> e)
    {
        // Record the event before publishing the active count so a fresh refresh is never treated as stale.
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, DateTime.UtcNow.Ticks);
        Interlocked.Increment(ref _activeProviderRefreshes);
        TouchAutoProbeActivity();
        SignalAutoProbeWorker();
    }

    private void OnProviderRefreshCompleted(object? sender, GenericEventArgs<BaseItem> e)
    {
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, DateTime.UtcNow.Ticks);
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

                if (!ProbeService.IsAutoProbeEnabled())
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

                DrainAutoProbeQueue(queue, batch);
                if (batch.Count == 0)
                {
                    continue;
                }

                _logger.LogInformation(
                    "FastSTRM: Library activity settled; processing an auto-probe batch of {Count} item(s)",
                    batch.Count);

                while (batch.Count > 0)
                {
                    if (IsAutoProbeBusy())
                    {
                        // Library activity resumed mid-batch; requeue the rest and wait for it to settle again.
                        while (batch.Count > 0)
                        {
                            queue.Enqueue(batch.Dequeue());
                        }

                        break;
                    }

                    var queued = batch.Dequeue();
                    try
                    {
                        if (!ProbeService.IsAutoProbeEnabled())
                        {
                            continue;
                        }

                        EnqueueSiblingStrmVersions(queued.ItemId, queued.DiscoveredIds, batch);

                        var item = _libraryManager.GetItemById(queued.ItemId);
                        if (!ProbeService.IsAutoProbeCandidate(item, autoProbeEnabled: true, out var runFullProbe))
                        {
                            continue;
                        }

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
                        _queuedAutoProbeIds.TryRemove(queued.ItemId, out _);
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
            return AutoProbeBusyPollInterval;
        }

        var lastActivityTicks = Interlocked.Read(ref _lastAutoProbeActivityUtcTicks);
        if (lastActivityTicks <= 0)
        {
            return TimeSpan.Zero;
        }

        var remaining = new DateTime(lastActivityTicks, DateTimeKind.Utc)
                        + AutoProbeQuietDelay
                        - DateTime.UtcNow;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private bool IsAutoProbeBusy()
    {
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
                (int)AutoProbeRefreshStaleTimeout.TotalSeconds);
        }

        return IsMediaLibraryRefreshRunning();
    }

    private bool IsProviderRefreshStale()
    {
        var lastTicks = Interlocked.Read(ref _lastProviderRefreshEventUtcTicks);
        return lastTicks <= 0
               || DateTime.UtcNow.Ticks - lastTicks >= AutoProbeRefreshStaleTimeout.Ticks;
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

    private static void DrainAutoProbeQueue(
        ConcurrentQueue<AutoProbeQueueItem> queue,
        Queue<AutoProbeQueueItem> batch)
    {
        while (queue.TryDequeue(out var queued))
        {
            batch.Enqueue(queued);
        }
    }

    private void ReleaseAutoProbeQueue(
        ConcurrentQueue<AutoProbeQueueItem> queue,
        Queue<AutoProbeQueueItem> batch)
    {
        while (batch.Count > 0)
        {
            _queuedAutoProbeIds.TryRemove(batch.Dequeue().ItemId, out _);
        }

        while (queue.TryDequeue(out var queued))
        {
            _queuedAutoProbeIds.TryRemove(queued.ItemId, out _);
        }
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
        => Interlocked.Exchange(ref _lastAutoProbeActivityUtcTicks, DateTime.UtcNow.Ticks);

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
        Guid itemId,
        HashSet<Guid>? discoveredIds,
        Queue<AutoProbeQueueItem>? currentBatch = null)
    {
        if (BaseItem.MediaSourceManager is null)
        {
            return;
        }

        var item = _libraryManager.GetItemById(itemId);
        if (item is not Video)
        {
            return;
        }

        var sources = BaseItem.MediaSourceManager.GetStaticMediaSources(item, false);
        if (sources is null || sources.Count <= 1)
        {
            return;
        }

        // Native alternate lists can span several items. Share the discovered IDs across this ItemAdded event.
        discoveredIds ??= new HashSet<Guid> { itemId };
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

    private readonly record struct AutoProbeQueueItem(Guid ItemId, HashSet<Guid>? DiscoveredIds);
}
