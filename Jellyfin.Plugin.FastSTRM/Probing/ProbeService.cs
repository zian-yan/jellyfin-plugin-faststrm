using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Configuration;
using FastSTRM.Probing.Iso;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

public sealed class ProbeService : IHostedService, IDisposable
{
    private const int MaxTrackedPlaybackAttempts = 4096;

    private static readonly TimeSpan ShutdownTaskTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan AutoProbeQuietDelay = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan AutoProbeBusyPollInterval = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan AutoProbeRefreshStaleTimeout = TimeSpan.FromMinutes(5);

    private static readonly string PluginVersion =
        typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown";

    private static readonly string BuildStamp = ReadBuildStamp();

    private static readonly TimeSpan SummaryCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StrmListCacheTtl = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan ProgressLogInterval = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(60);

    public const string IncrementalMode = "Incremental";

    public const string FullMode = "Full";

    public const string ClearingState = "Clearing";

    private static readonly TimeSpan PlaybackProbeRetryInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan IsoUnsupportedTtl = TimeSpan.FromMinutes(30);

    private const int MaxIsoUnsupportedEntries = 2048;

    private static readonly TimeSpan[] PlaybackProbeRetryDelays =
    {
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30)
    };

    private readonly ILibraryManager _libraryManager;
    private readonly IDirectoryService _directoryService;
    private readonly IProviderManager _providerManager;
    private readonly ITaskManager _taskManager;
    private readonly ISessionManager _sessionManager;
    private readonly IMediaStreamRepository _mediaStreams;
    private readonly IChapterRepository _chapters;
    private readonly RemoteSizeService _remoteSize;
    private readonly IsoMediaProbeService _isoProbe;
    private readonly StreamInfoWriteService _streamInfoWriter;
    private readonly ILogger<ProbeService> _logger;

    private readonly ConcurrencyGate _probeGate;
    private long _nextSessionCheck;
    private bool _playing;

    private readonly ProbePacing _pacing;

    private readonly object _lock = new();
    private readonly object _summaryLock = new();

    private readonly ConcurrentDictionary<Guid, byte> _playbackProbeInFlight = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _playbackProbeCancellation = new();
    private readonly ConcurrentDictionary<Guid, Task> _playbackProbeTasks = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _lastPlaybackProbeAttemptUtc = new();
    private readonly SharedWork<(Guid, string?), RemoteSizeTrigger> _fullProbes = new();
    private readonly object _probeProviderLock = new();
    private ConcurrentQueue<AutoProbeQueueItem>? _autoProbeQueue;
    private readonly SemaphoreSlim _autoProbeSignal = new(0, 1);
    private Task? _autoWorker;
    private readonly ConcurrentDictionary<Guid, byte> _queuedAutoProbeIds = new();
    private ICustomMetadataProvider<Video>? _probeProvider;
    private int _probeProviderMissingLogged;
    private int _activeProviderRefreshes;
    private long _lastProviderRefreshEventUtcTicks;
    private long _lastAutoProbeActivityUtcTicks;
    private readonly object _isoUnsupportedLock = new();
    private readonly Dictionary<Guid, long> _isoUnsupportedUntilUtc = new();

    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _shutdownCts;
    private Task? _probeTask;
    private int _probeGeneration;
    private volatile bool _stopping;

    private int _disposed;

    private long _lastProgressLogTicks;

    private volatile SummarySnapshot? _summaryCache;

    private volatile StrmItemSnapshot? _strmItems;

    private int _libraryRevision;

    private int _summaryRefreshRunning;

    private long _lastPruneUtcTicks;

    private readonly object _detailProbeLock = new();

    private Guid _detailProbeItemId;

    private string _detailProbeRunState = "Idle";

    private int _detailProbeRunTotal;

    private int _detailProbeProcessed;

    private int _detailProbeSupplemented;

    private int _detailProbeFailed;

    private string _detailProbeMessage = string.Empty;


    private volatile string _state = "Idle";

    private int _totalItems;

    private int _processedItems;

    private volatile string _currentItemName = string.Empty;

    public ProbeService(
        ILibraryManager libraryManager,
        IDirectoryService directoryService,
        IProviderManager providerManager,
        ITaskManager taskManager,
        ISessionManager sessionManager,
        IMediaStreamRepository mediaStreams,
        IChapterRepository chapters,
        RemoteSizeService remoteSize,
        IsoMediaProbeService isoProbe,
        StreamInfoWriteService streamInfoWriter,
        ILogger<ProbeService> logger)
    {
        _libraryManager = libraryManager;
        _directoryService = directoryService;
        _providerManager = providerManager;
        _taskManager = taskManager;
        _sessionManager = sessionManager;
        _probeGate = new ConcurrencyGate(GetActiveProbeLimit);
        _mediaStreams = mediaStreams;
        _chapters = chapters;
        _remoteSize = remoteSize;
        _isoProbe = isoProbe;
        _streamInfoWriter = streamInfoWriter;
        _logger = logger;
        _pacing = new ProbePacing(ReadPacingSettings, OnPacingPause);
    }

    public string State
    {
        get => _state;
        private set => _state = value;
    }

    public int TotalItems => Volatile.Read(ref _totalItems);

    public int ProcessedItems => Volatile.Read(ref _processedItems);

    public string CurrentItemName
    {
        get => _currentItemName;
        private set => _currentItemName = value ?? string.Empty;
    }

    public (string State, int Processed, int Total, string CurrentItem) GetStatus()
    {
        lock (_lock)
        {
            return (State, ProcessedItems, TotalItems, CurrentItemName);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stopping = false;

        _logger.LogInformation(
            "FastSTRM {Version} loaded (FastSTRM.dll built {BuiltAt}); remote size requests go {Transport}, timeout {TimeoutSeconds}s",
            PluginVersion,
            BuildStamp,
            RemoteSizeService.DescribeTransport(),
            Plugin.Instance?.Configuration?.GetRemoteSizeTimeoutSeconds()
                ?? PluginConfiguration.DefaultRemoteSizeTimeoutSeconds);

        if (RemoteSizeService.HasProxyConfigured()
            && Plugin.Instance?.Configuration?.AllowPrivateNetworkTargets != true)
        {
            _logger.LogWarning(
                "FastSTRM: Remote size requests go {Transport}; a configured proxy bypasses the connection-time address filter, so private-target protection relies on the pre-request DNS lookup only",
                RemoteSizeService.DescribeTransport());
        }

        CancelQuietly(_shutdownCts, "FastSTRM: Stopping previous auto-probe worker");
        _shutdownCts?.Dispose();
        _shutdownCts = new CancellationTokenSource();
        var queue = new ConcurrentQueue<AutoProbeQueueItem>();
        _autoProbeQueue = queue;
        Interlocked.Exchange(ref _activeProviderRefreshes, 0);
        Interlocked.Exchange(ref _lastProviderRefreshEventUtcTicks, 0);
        Interlocked.Exchange(ref _lastAutoProbeActivityUtcTicks, 0);

        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;
        _providerManager.RefreshStarted += OnProviderRefreshStarted;
        _providerManager.RefreshCompleted += OnProviderRefreshCompleted;
        _taskManager.TaskCompleted += OnTaskCompleted;

        _autoWorker = Task.Run(() => RunAutoProbeWorkerAsync(queue, _shutdownCts.Token), CancellationToken.None);

        _libraryManager.ItemAdded -= OnItemAdded;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
        _libraryManager.ItemAdded += OnItemAdded;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;

        QueueSummaryRefresh();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        _autoProbeQueue = null;

        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;

        _libraryManager.ItemAdded -= OnItemAdded;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;

        CancelQuietly(_shutdownCts, "FastSTRM: Error while cancelling pending background probes");

        StopProbe();

        var pending = new List<Task>();
        Task? batchTask;
        lock (_lock)
        {
            batchTask = _probeTask;
        }

        if (batchTask is not null)
        {
            pending.Add(batchTask);
        }

        pending.AddRange(_playbackProbeTasks.Values);
        if (_autoWorker is not null)
        {
            pending.Add(_autoWorker);
        }

        var running = pending.Where(task => !task.IsCompleted).ToArray();
        if (running.Length == 0)
        {
            return;
        }

        var all = Task.WhenAll(running);
        var completed = await Task.WhenAny(all, Task.Delay(ShutdownTaskTimeout, cancellationToken))
            .ConfigureAwait(false);
        if (!ReferenceEquals(completed, all))
        {
            _logger.LogWarning(
                "FastSTRM: {Count} background probe task(s) did not finish within {Timeout}s of shutdown",
                running.Length,
                (int)ShutdownTaskTimeout.TotalSeconds);
            return;
        }

        try
        {
            await all.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Background probe task failed during shutdown");
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (_stopping)
        {
            return;
        }

        var autoProbeEnabled = Plugin.Instance?.Configuration is { EnableAutoProbe: true };
        if (!IsAutoProbeCandidate(e.Item, autoProbeEnabled, out _))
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
        if (e.Task is null || !IsMediaLibraryRefreshTask(e.Task))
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

                if (!IsAutoProbeEnabled())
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
                        if (!IsAutoProbeEnabled())
                        {
                            continue;
                        }

                        EnqueueSiblingStrmVersions(queued.ItemId, queued.DiscoveredIds, batch);

                        var item = _libraryManager.GetItemById(queued.ItemId);
                        if (!IsAutoProbeCandidate(item, autoProbeEnabled: true, out var runFullProbe))
                        {
                            continue;
                        }

                        await RunAutoProbeAsync(item!, runFullProbe, ct).ConfigureAwait(false);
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

                if (IsMediaLibraryRefreshTask(task))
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

    private static bool IsMediaLibraryRefreshTask(IScheduledTaskWorker task)
    {
        var scheduled = task.ScheduledTask;
        return IsMediaLibraryRefreshTask(
            scheduled?.Key,
            scheduled?.Name ?? task.Name,
            scheduled?.Category ?? task.Category);
    }

    internal static bool IsMediaLibraryRefreshTask(string? key, string? name, string? category)
    {
        if (string.Equals(key, "RefreshLibrary", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "RefreshMediaLibrary", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "ScanMediaLibrary", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.Equals(category, "Library", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("Scan Media Library", StringComparison.OrdinalIgnoreCase)
               || name.Contains("Refresh Media Library", StringComparison.OrdinalIgnoreCase)
               || name.Contains("扫描媒体库", StringComparison.Ordinal)
               || name.Contains("刷新媒体库", StringComparison.Ordinal);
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
            if (IsAutoProbeCandidate(alt, autoProbeEnabled: true, out _))
            {
                discoveredIds.Add(altId);
                TryEnqueueAutoProbe(altId, discoveredIds, currentBatch);
            }
        }
    }

    private static bool IsAutoProbeEnabled()
        => Plugin.Instance?.Configuration is { EnableAutoProbe: true };

    private static bool IsAutoProbeCandidate(BaseItem? item, bool autoProbeEnabled, out bool runFullProbe)
    {
        runFullProbe = false;
        return item is not null
               && item.Id != Guid.Empty
               && item.MediaType == MediaType.Video
               && !item.IsVirtualItem
               && ShouldHandleNewItem(item, autoProbeEnabled, out runFullProbe);
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        Interlocked.Increment(ref _libraryRevision);
        if (e.Item is { } item)
        {
            if (StrmItem.IsStrm(item))
            {
                StrmItem.Invalidate(item.Path!);
            }

            lock (_isoUnsupportedLock)
            {
                _isoUnsupportedUntilUtc.Remove(item.Id);
            }
        }
    }

    private static bool ShouldHandle(BaseItem item, bool enabled, out bool runFullProbe)
    {
        runFullProbe = false;

        if (!enabled || !StrmItem.IsStrm(item))
        {
            return false;
        }

        var canProbe = !StrmItem.IsProbeUnsupported(item) || CanProbeIso(item);
        runFullProbe = !StrmItem.HasStreamInfo(item) && canProbe;
        return runFullProbe || RemoteSizeService.IsRemoteSizeMissing(item);
    }

    private static bool CanProbeIso(BaseItem item)
        => StrmItem.IsIsoImage(item)
           && Plugin.Instance?.Configuration?.EnableIsoProbe == true;

    internal static bool ShouldHandleNewItem(BaseItem item, bool autoProbeEnabled, out bool runFullProbe)
    {
        return ShouldHandle(item, autoProbeEnabled, out runFullProbe);
    }

    internal static bool ShouldHandlePlaybackProbe(
        BaseItem item,
        EffectivePlaybackPolicy policy,
        out bool runFullProbe)
    {
        return ShouldHandle(item, policy.ShouldProbeInBackground, out runFullProbe);
    }

    internal static RemoteSizeTrigger GetRemoteSizeTrigger(string? mode)
        => string.Equals(mode, FullMode, StringComparison.OrdinalIgnoreCase)
            ? RemoteSizeTrigger.ManualFullProbe
            : RemoteSizeTrigger.ManualIncrementalProbe;

    private async Task RunAutoProbeAsync(BaseItem item, bool runFullProbe, CancellationToken cancellationToken)
    {
        var started = false;

        try
        {
            await WaitForProbePacingAsync(cancellationToken).ConfigureAwait(false);

            using var slot = await AcquireProbeSlotAsync(cancellationToken).ConfigureAwait(false);
            started = true;

            if (runFullProbe)
            {
                _logger.LogInformation("FastSTRM: Auto-probing new item {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
                await ProbeItemAsync(item, RemoteSizeTrigger.ItemAdded, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _logger.LogDebug(
                    "FastSTRM: Filling in the remote size of new item {Name}",
                    LogSafe.Name(item, LogSafe.MaxLoggedLength));
                await FillRemoteSizeAsync(item, RemoteSizeTrigger.ItemAdded, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("FastSTRM: Auto-probe of {Name} was cancelled", LogSafe.Name(item, LogSafe.MaxLoggedLength));
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FastSTRM: Auto-probe failed for {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
        finally
        {
            if (started)
            {
                _pacing.NotifyCompleted();
            }
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        if (Plugin.Instance?.Configuration?.CancelBackgroundProbeOnPlaybackStop != true)
        {
            return;
        }

        var item = e.Item;
        if (item is null)
        {
            return;
        }

        if (IsAnotherSessionPlaying(item, e.Session))
        {
            _logger.LogDebug(
                "FastSTRM: Playback of {Name} stopped in one session but another session is still playing it; keeping its background probe",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));
            return;
        }

        if (CancelPlaybackProbe(item.Id))
        {
            _logger.LogInformation(
                "FastSTRM: Playback of {Name} stopped, cancelling its background probe",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
    }

    private bool CancelPlaybackProbe(Guid itemId)
    {
        if (!_playbackProbeCancellation.TryGetValue(itemId, out var cts))
        {
            return false;
        }

        _lastPlaybackProbeAttemptUtc.TryRemove(itemId, out _);

        try
        {
            cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (AggregateException ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Error while cancelling the background probe of {ItemId}", itemId);
            return false;
        }
    }

    private bool IsAnotherSessionPlaying(BaseItem item, SessionInfo? stoppingSession)
        => AnySessionPlaying(item, stoppingSession?.Id, out _);

    private bool ShouldSkipProbeForStoppedPlayback(BaseItem item)
    {
        if (Plugin.Instance?.Configuration?.CancelBackgroundProbeOnPlaybackStop != true)
        {
            return false;
        }

        var playing = AnySessionPlaying(item, null, out var sessionCount);
        return sessionCount > 0 && !playing;
    }

    private bool AnySessionPlaying(BaseItem item, string? excludeSessionId, out int sessionCount)
    {
        sessionCount = 0;

        try
        {
            foreach (var session in _sessionManager.Sessions)
            {
                sessionCount++;

                if (session.NowPlayingItem is not null
                    && session.NowPlayingItem.Id == item.Id
                    && (excludeSessionId is null
                        || !string.Equals(session.Id, excludeSessionId, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to inspect playback sessions for {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
            sessionCount = 0;
            return false;
        }
    }

    public static bool TryParseMode(string? mode, out string normalized)
    {
        normalized = FullMode;

        if (string.Equals(mode, FullMode, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        normalized = IncrementalMode;
        return string.IsNullOrWhiteSpace(mode)
               || string.Equals(mode, IncrementalMode, StringComparison.OrdinalIgnoreCase);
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

    private void QueueSummaryRefresh()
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

    private static bool IsFresh(long utcTicks, long nowTicks, TimeSpan ttl)
    {
        var age = nowTicks - utcTicks;
        return age >= 0 && age < ttl.Ticks;
    }

    public bool StartProbe(string mode)
    {
        if (!TryParseMode(mode, out var normalizedMode))
        {
            return false;
        }

        return StartBackground(
            (cts, generation) => RunProbeAsync(normalizedMode, cts, generation),
            "Running",
            "FastSTRM: Unable to start the probe task",
            resetPacing: true);
    }

    public bool StartClearStreamInfo()
        => StartBackground(
            RunClearStreamInfoAsync,
            ClearingState,
            "FastSTRM: Unable to start the stream-info cleanup",
            resetPacing: false);

    /// <summary>
    /// Starts an admin-triggered probe that only fills in the .strm items of a single series or
    /// movie that have no stream information yet. Already probed items are never selected or
    /// touched.
    /// </summary>
    public SeriesProbeStartResult StartSeriesProbe(Guid itemId)
    {
        if (itemId == Guid.Empty || TryGetProbeTarget(itemId) is null)
        {
            return SeriesProbeStartResult.NotFound;
        }

        var started = StartBackground(
            (cts, generation) => RunDetailProbeAsync(itemId, cts, generation),
            "Running",
            "FastSTRM: Unable to start the single-item probe task",
            resetPacing: true,
            onStarted: () => ResetDetailProbeRun(itemId));

        return started ? SeriesProbeStartResult.Started : SeriesProbeStartResult.Busy;
    }

    /// <summary>
    /// Returns the current single-item probe state and the live probed/unprobed counts for the
    /// series or movie. Returns null when the id does not identify an existing series or movie.
    /// </summary>
    public SeriesProbeStatus? GetSeriesProbeStatus(Guid itemId)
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
        var message = string.Empty;

        lock (_detailProbeLock)
        {
            if (_detailProbeItemId == itemId)
            {
                state = _detailProbeRunState;
                runTotal = _detailProbeRunTotal;
                processed = _detailProbeProcessed;
                supplemented = _detailProbeSupplemented;
                failed = _detailProbeFailed;
                message = _detailProbeMessage;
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
            message,
            target is Movie ? "Movie" : "Series");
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

    private void ResetDetailProbeRun(Guid itemId)
    {
        lock (_detailProbeLock)
        {
            _detailProbeItemId = itemId;
            _detailProbeRunState = "Running";
            _detailProbeRunTotal = 0;
            _detailProbeProcessed = 0;
            _detailProbeSupplemented = 0;
            _detailProbeFailed = 0;
            _detailProbeMessage = string.Empty;
        }
    }

    private void SetDetailProbeResult(
        Guid itemId,
        string state,
        int processed,
        int supplemented,
        int failed,
        string message)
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
            _detailProbeMessage = message;
        }
    }

    private async Task RunDetailProbeAsync(
        Guid itemId,
        CancellationTokenSource cts,
        int generation)
    {
        var ct = cts.Token;
        var supplemented = 0;
        var failed = 0;
        var processed = 0;

        try
        {
            var target = TryGetProbeTarget(itemId);
            if (target is null)
            {
                SetDetailProbeResult(itemId, "Failed", 0, 0, 0, "探测失败，请查看服务端日志。");
                return;
            }

            var candidates = SeriesProbeSelection.SelectCandidates(GetProbeTargetStrmItems(target, ct));
            var total = candidates.Count;

            lock (_lock)
            {
                if (generation == _probeGeneration)
                {
                    Volatile.Write(ref _totalItems, total);
                }
            }

            lock (_detailProbeLock)
            {
                if (_detailProbeItemId == itemId)
                {
                    _detailProbeRunTotal = total;
                }
            }

            if (total == 0)
            {
                SetDetailProbeResult(
                    itemId,
                    "Completed",
                    0,
                    0,
                    0,
                    target is Movie ? "当前电影没有尚未探测的媒体条目。" : "当前剧集没有尚未探测的媒体条目。");
                return;
            }

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = GetConfiguredProbeLimit(),
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(candidates, options, async (item, token) =>
            {
                var name = LogSafe.Name(item, LogSafe.MaxDisplayedLength);
                var started = false;
                var succeeded = false;

                try
                {
                    await WaitForProbePacingAsync(token).ConfigureAwait(false);

                    using var slot = await AcquireProbeSlotAsync(token).ConfigureAwait(false);
                    started = true;

                    CurrentItemName = name;
                    await ProbeItemAsync(item, RemoteSizeTrigger.ManualFullProbe, token).ConfigureAwait(false);
                    succeeded = GetProbedRuntimeTicks(item) is > 0;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "FastSTRM: Single-item probe failed for {Name}, skipping", name);
                }
                finally
                {
                    if (started)
                    {
                        _pacing.NotifyCompleted();
                    }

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

            var message = failed > 0
                ? $"探测完成：成功补充 {supplemented} 条，失败 {failed} 条。"
                : $"探测完成：成功补充 {supplemented} 条。";

            SetDetailProbeResult(itemId, "Completed", processed, supplemented, failed, message);
            _logger.LogInformation(
                "FastSTRM: Single-item probe of {ItemId} completed: supplemented {Supplemented}/{Total} item(s), failed {Failed}",
                itemId,
                supplemented,
                total,
                failed);
        }
        catch (OperationCanceledException)
        {
            SetDetailProbeResult(
                itemId,
                "Cancelled",
                processed,
                supplemented,
                failed,
                $"探测已取消：已补充 {supplemented} 条。");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FastSTRM: Single-item probe failed unexpectedly");
            SetDetailProbeResult(itemId, "Failed", processed, supplemented, failed, "探测失败，请查看服务端日志。");
        }
        finally
        {
            QueueSummaryRefresh();
            FinishRun(generation, cts);
        }
    }

    private bool StartBackground(
        Func<CancellationTokenSource, int, Task> work,
        string runningState,
        string failureMessage,
        bool resetPacing,
        Action? onStarted = null)
    {
        CancellationTokenSource cts;
        int generation;

        lock (_lock)
        {
            if (State != "Idle")
            {
                return false;
            }

            State = runningState;
            Volatile.Write(ref _totalItems, 0);
            Volatile.Write(ref _processedItems, 0);
            CurrentItemName = string.Empty;

            cts = new CancellationTokenSource();
            _cts = cts;
            generation = ++_probeGeneration;
            onStarted?.Invoke();
        }

        if (resetPacing)
        {
            _pacing.Reset();
        }

        Task task;
        try
        {
            task = Task.Run(() => work(cts, generation));
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                if (generation == _probeGeneration)
                {
                    State = "Idle";
                    _cts = null;
                    _probeTask = null;
                }
            }

            cts.Dispose();
            _logger.LogError(ex, failureMessage);
            return false;
        }

        lock (_lock)
        {
            if (generation == _probeGeneration)
            {
                _probeTask = task.IsCompleted ? null : task;
            }
        }

        return true;
    }

    private async Task RunClearStreamInfoAsync(CancellationTokenSource cts, int generation)
    {
        var ct = cts.Token;

        try
        {
            var items = GetStrmItems(forceRefresh: true, ct);
            var total = items.Count;

            lock (_lock)
            {
                if (generation == _probeGeneration)
                {
                    Volatile.Write(ref _totalItems, total);
                }
            }

            var index = 0;
            var cleared = 0;
            Volatile.Write(ref _lastProgressLogTicks, 0);

            _remoteSize.ClearCache();

            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();

                var name = LogSafe.Name(item, LogSafe.MaxDisplayedLength);
                CurrentItemName = name;
                LogProgress(Interlocked.Increment(ref index), total, name);

                try
                {
                    _mediaStreams.SaveMediaStreams(item.Id, Array.Empty<MediaStream>(), ct);

                    item.RunTimeTicks = null;
                    item.Size = ReadStrmFileLength(item);

                    await _libraryManager
                        .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, ct)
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

                Interlocked.Increment(ref _processedItems);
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
            FinishRun(generation, cts);
        }
    }

    private void FinishRun(int generation, CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (generation == _probeGeneration)
            {
                State = "Idle";
                CurrentItemName = string.Empty;
                _cts = null;
                _probeTask = null;
            }
        }

        cts.Dispose();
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

    public void StopProbe()
    {
        lock (_lock)
        {
            if (State != "Running" && State != ClearingState)
            {
                return;
            }

            State = "Stopping";
            CancelQuietly(_cts, "FastSTRM: Error while cancelling the probe task");
        }
    }

    internal static void ScheduleFromScope(
        IServiceProvider serviceProvider,
        BaseItem item,
        EffectivePlaybackPolicy policy,
        int delaySeconds,
        ILogger logger)
    {
        try
        {
            (serviceProvider.GetService(typeof(ProbeService)) as ProbeService)
                ?.SchedulePlaybackProbe(item, policy, delaySeconds);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "FastSTRM: Unable to schedule a background probe for {Name}", LogSafe.Name(item));
        }
    }

    public bool SchedulePlaybackProbe(BaseItem item, EffectivePlaybackPolicy policy, int delaySeconds)
    {
        if (_stopping)
        {
            return false;
        }

        if (State != "Idle")
        {
            return false;
        }

        if (!ShouldHandlePlaybackProbe(item, policy, out var runFullProbe))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        PrunePlaybackProbeAttempts(now);
        if (_lastPlaybackProbeAttemptUtc.TryGetValue(item.Id, out var lastAttempt)
            && now - lastAttempt < PlaybackProbeRetryInterval)
        {
            return false;
        }

        if (!_playbackProbeInFlight.TryAdd(item.Id, 0))
        {
            return false;
        }

        CancellationTokenSource? probeCts = null;
        try
        {
            _lastPlaybackProbeAttemptUtc[item.Id] = now;

            var initialDelay = TimeSpan.FromSeconds(
                Math.Clamp(delaySeconds, 0, PluginConfiguration.MaxBackgroundProbeDelaySeconds));

            probeCts = CancellationTokenSource.CreateLinkedTokenSource(
                _shutdownCts?.Token ?? CancellationToken.None);

            if (runFullProbe)
            {
                _playbackProbeCancellation[item.Id] = probeCts;
            }

            var task = Task.Run(() => RunPlaybackProbeAsync(item, runFullProbe, initialDelay, probeCts));
            TrackTask(_playbackProbeTasks, item.Id, task);

            return true;
        }
        catch (Exception ex)
        {
            _playbackProbeInFlight.TryRemove(item.Id, out _);
            _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);
            if (_playbackProbeCancellation.TryRemove(item.Id, out var cts))
            {
                cts.Dispose();
            }
            else
            {
                probeCts?.Dispose();
            }

            _logger.LogDebug(ex, "FastSTRM: Unable to schedule a background probe for {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
            return false;
        }
    }

    private async Task RunPlaybackProbeAsync(
        BaseItem item,
        bool runFullProbe,
        TimeSpan initialDelay,
        CancellationTokenSource probeCts)
    {
        try
        {
            var token = probeCts.Token;

            if (!runFullProbe)
            {
                _logger.LogInformation(
                    "FastSTRM: Filling in the remote size of {Name} in the background after playback started",
                    LogSafe.Name(item, LogSafe.MaxLoggedLength));

                await Task.Delay(initialDelay, token).ConfigureAwait(false);

                if (State != "Idle")
                {
                    _logger.LogDebug(
                        "FastSTRM: Dropping the remote size lookup of {Name} because a batch probe is running",
                        LogSafe.Name(item, LogSafe.MaxLoggedLength));
                    return;
                }

                var size = await ResolveRemoteSizeInSlotAsync(item, RemoteSizeTrigger.PlaybackProbe, token)
                    .ConfigureAwait(false);

                if (size is not null)
                {
                    _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);
                }

                return;
            }

            _logger.LogInformation(
                "FastSTRM: Playback started before {Name} was probed, filling in duration and remote size in the background",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));

            _logger.LogDebug(
                "FastSTRM: Waiting {Delay}s before probing {Name} so the probe does not compete with the player opening the same stream",
                (int)initialDelay.TotalSeconds,
                LogSafe.Name(item, LogSafe.MaxLoggedLength));

            await Task.Delay(initialDelay, token).ConfigureAwait(false);

            for (var attempt = 0; ; attempt++)
            {
                if (State != "Idle")
                {
                    _logger.LogDebug(
                        "FastSTRM: Dropping background probe of {Name} because a batch probe is running",
                        LogSafe.Name(item, LogSafe.MaxLoggedLength));
                    return;
                }

                if (ShouldSkipProbeForStoppedPlayback(item))
                {
                    _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);
                    _logger.LogInformation(
                        "FastSTRM: Playback of {Name} has stopped, skipping the background probe",
                        LogSafe.Name(item, LogSafe.MaxLoggedLength));
                    return;
                }

                await ProbeItemInSlotAsync(item, RemoteSizeTrigger.PlaybackProbe, token).ConfigureAwait(false);

                var probedRuntimeTicks = GetProbedRuntimeTicks(item);
                if (probedRuntimeTicks is > 0)
                {
                    _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);

                    _logger.LogInformation(
                        "FastSTRM: Background probe of {Name} finished (RunTimeTicks={RunTimeTicks})",
                        LogSafe.Name(item, LogSafe.MaxLoggedLength),
                        probedRuntimeTicks);
                    return;
                }

                if (StrmItem.IsProbeUnsupported(item) && !CanProbeIso(item))
                {
                    _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);
                    _logger.LogInformation(
                        "FastSTRM: {Name} is a disc image that ffprobe cannot read; skipping further probe attempts",
                        LogSafe.Name(item, LogSafe.MaxLoggedLength));
                    return;
                }

                if (attempt >= PlaybackProbeRetryDelays.Length)
                {
                    _logger.LogWarning(
                        "FastSTRM: Background probe of {Name} produced no stream info after {Attempts} attempt(s), retrying at most once every {Interval}",
                        LogSafe.Name(item, LogSafe.MaxLoggedLength),
                        attempt + 1,
                        PlaybackProbeRetryInterval);
                    return;
                }

                var retryDelay = PlaybackProbeRetryDelays[attempt];
                _logger.LogWarning(
                    "FastSTRM: Background probe of {Name} produced no stream info (RunTimeTicks=null); "
                    + "retrying in {Delay}s (retry {Retry}/{MaxRetries})",
                    LogSafe.Name(item, LogSafe.MaxLoggedLength),
                    (int)retryDelay.TotalSeconds,
                    attempt + 1,
                    PlaybackProbeRetryDelays.Length);

                await Task.Delay(retryDelay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug(
                "FastSTRM: Background probe of {Name} was cancelled because playback stopped or the server is shutting down",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Background playback probe failed for {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
        finally
        {
            _playbackProbeInFlight.TryRemove(item.Id, out _);
            _playbackProbeCancellation.TryRemove(
                new KeyValuePair<Guid, CancellationTokenSource>(item.Id, probeCts));
            probeCts.Dispose();
        }
    }

    private async Task RunProbeAsync(string mode, CancellationTokenSource cts, int generation)
    {
        var ct = cts.Token;

        try
        {
            var trigger = GetRemoteSizeTrigger(mode);
            var incremental = trigger == RemoteSizeTrigger.ManualIncrementalProbe;

            var items = GetStrmItems(forceRefresh: true, ct);
            if (incremental)
            {
                var pending = new List<BaseItem>();
                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!StrmItem.HasStreamInfo(item) || RemoteSizeService.IsRemoteSizeMissing(item))
                    {
                        pending.Add(item);
                    }
                }

                items = pending;
            }

            lock (_lock)
            {
                if (generation == _probeGeneration)
                {
                    Volatile.Write(ref _totalItems, items.Count);
                }
            }

            var total = items.Count;
            var probeIndex = 0;
            Volatile.Write(ref _lastProgressLogTicks, 0);

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = GetConfiguredProbeLimit(),
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(items, options, async (item, token) =>
            {
                var name = LogSafe.Name(item, LogSafe.MaxDisplayedLength);
                var started = false;

                try
                {
                    await WaitForProbePacingAsync(token).ConfigureAwait(false);

                    using var slot = await AcquireProbeSlotAsync(token).ConfigureAwait(false);
                    started = true;

                    var index = Interlocked.Increment(ref probeIndex);
                    CurrentItemName = name;
                    LogProgress(index, total, name);

                    if (incremental && StrmItem.HasStreamInfo(item))
                    {
                        await FillRemoteSizeAsync(item, trigger, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await ProbeItemAsync(item, trigger, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "FastSTRM: Probe failed for {Name}, skipping", name);
                }
                finally
                {
                    if (started)
                    {
                        _pacing.NotifyCompleted();
                    }
                }

                Interlocked.Increment(ref _processedItems);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FastSTRM: Probe task failed unexpectedly");
        }
        finally
        {
            FinishRun(generation, cts);
        }
    }

    private void LogProgress(int index, int total, string name)
    {
        var now = DateTime.UtcNow.Ticks;
        var last = Interlocked.Read(ref _lastProgressLogTicks);
        if (index != 1 && index != total && now - last < ProgressLogInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastProgressLogTicks, now, last) != last)
        {
            return;
        }

        _logger.LogInformation("FastSTRM: Probing [{Index}/{Total}] {Name}", index, total, name);
    }

    private static int GetConfiguredProbeLimit()
        => Plugin.Instance?.Configuration?.GetMaxConcurrentProbes() ?? PluginConfiguration.MinConcurrentProbes;

    // Called under the gate lock. Don't enumerate host sessions for each queued item.
    private int GetActiveProbeLimit()
    {
        var limit = GetConfiguredProbeLimit();
        if (limit <= 1)
        {
            return limit;
        }

        var now = Environment.TickCount64;
        if (now >= _nextSessionCheck)
        {
            _nextSessionCheck = now + 2000;
            try
            {
                _playing = _sessionManager.Sessions.Any(s => s.NowPlayingItem is not null && s.PlayState?.IsPaused != true);
            }
            catch (Exception ex)
            {
                _playing = false;
                _logger.LogDebug(ex, "FastSTRM: Cannot determine active playback; retaining configured concurrency");
            }
        }

        return _playing ? Math.Max(1, limit / 2) : limit;
    }

    private Task<ConcurrencyGate.Lease> AcquireProbeSlotAsync(CancellationToken cancellationToken)
        => _probeGate.AcquireAsync(cancellationToken);

    private Task WaitForProbePacingAsync(CancellationToken cancellationToken)
        => _pacing.WaitForStartSlotAsync(cancellationToken);

    private static ProbePacingSettings ReadPacingSettings()
    {
        var configuration = Plugin.Instance?.Configuration;
        return configuration is null
            ? default
            : new ProbePacingSettings(
                configuration.GetProbeIntervalMs(),
                configuration.GetProbeBatchSize(),
                configuration.GetProbeBatchPauseSeconds());
    }

    private void OnPacingPause(int seconds, int count)
        => _logger.LogInformation(
            "FastSTRM: Pausing {Seconds}s after {Count} probes to avoid source rate limits",
            seconds,
            count);

    private async Task<long?> ResolveRemoteSizeInSlotAsync(BaseItem item, RemoteSizeTrigger trigger, CancellationToken ct)
    {
        using var slot = await AcquireProbeSlotAsync(ct).ConfigureAwait(false);
        return await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
    }

    private async Task ProbeItemInSlotAsync(BaseItem item, RemoteSizeTrigger trigger, CancellationToken ct)
    {
        using var slot = await AcquireProbeSlotAsync(ct).ConfigureAwait(false);
        await ProbeItemAsync(item, trigger, ct).ConfigureAwait(false);
    }

    private static void TrackTask(ConcurrentDictionary<Guid, Task> tasks, Guid id, Task task)
    {
        tasks[id] = task;

        _ = task.ContinueWith(
            completed => tasks.TryRemove(new KeyValuePair<Guid, Task>(id, completed)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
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

    private async Task ProbeItemAsync(BaseItem item, RemoteSizeTrigger trigger, CancellationToken ct)
    {
        if (trigger != RemoteSizeTrigger.ManualFullProbe && StrmItem.HasStreamInfo(item))
        {
            await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
            return;
        }

        var completed = await _fullProbes.RunAsync((item.Id, item.Path), async sharedCt =>
        {
            await ProbeCoreAsync(item, trigger, sharedCt).ConfigureAwait(false);
            return trigger;
        }, ct).ConfigureAwait(false);

        if (trigger == RemoteSizeTrigger.ManualFullProbe && completed != trigger)
        {
            await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
        }
    }

    private async Task ProbeCoreAsync(BaseItem item, RemoteSizeTrigger trigger, CancellationToken ct)
    {
        if (CanProbeIso(item))
        {
            if (await ProbeIsoAsync(item, trigger, ct).ConfigureAwait(false))
            {
                return;
            }

            await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
            return;
        }

        if (StrmItem.IsProbeUnsupported(item))
        {
            _logger.LogDebug(
                "FastSTRM: Skipping ffprobe for disc image {Name}; only its remote size is resolved",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));

            await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
            return;
        }

        if (trigger == RemoteSizeTrigger.ItemAdded)
        {
            await WriteStreamInfoOnlyAsync(item, ct).ConfigureAwait(false);
            await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
            return;
        }

        // FFProbeVideoInfo.FetchEmbeddedInfo assigns fields such as Name and ForcedSortName from
        // the media file's embedded metadata, replacing what was scraped. Capture the metadata
        // first and put it back after the probe.
        var metadata = ProbeMetadataSnapshot.Capture(item);
        var chapters = _chapters.GetChapters(item.Id)?.ToArray();
        var refreshOptions = new MetadataRefreshOptions(_directoryService)
        {
            EnableRemoteContentProbe = true,
            MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
            ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
            ReplaceAllMetadata = false,
            ReplaceAllImages = false
        };

        try
        {
            if (!await TryDirectProbeAsync(item, refreshOptions, ct).ConfigureAwait(false))
            {
                await item.RefreshMetadata(refreshOptions, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Official probe failed for {Name}; still resolving its remote size", LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
        finally
        {
            await RestoreProbeMetadataAsync(item, metadata, chapters).ConfigureAwait(false);
        }

        await FillRemoteSizeAsync(item, trigger, ct).ConfigureAwait(false);
    }

    private async Task WriteStreamInfoOnlyAsync(BaseItem item, CancellationToken ct)
    {
        try
        {
            await _streamInfoWriter.TryWriteAsync(item, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "FastSTRM: Independent stream-info write failed for {Name}",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
    }

    /// <summary>
    /// Prefers invoking Jellyfin's built-in <c>ProbeProvider</c> directly so the probe cannot run the
    /// remote metadata providers (TMDb/TVDb/OMDb) again and overwrite freshly scraped metadata.
    /// Falls back to <see cref="BaseItem.RefreshMetadata(MetadataRefreshOptions, CancellationToken)"/>
    /// only when the provider cannot be resolved.
    /// </summary>
    private async Task<bool> TryDirectProbeAsync(
        BaseItem item,
        MetadataRefreshOptions options,
        CancellationToken ct)
    {
        if (item is not Video video)
        {
            return false;
        }

        var provider = ResolveProbeProvider(video);
        if (provider is null)
        {
            return false;
        }

        var updateType = await provider.FetchAsync(video, options, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        if (updateType > ItemUpdateType.None)
        {
            await video.UpdateToRepositoryAsync(updateType, ct).ConfigureAwait(false);
        }

        return true;
    }

    internal ICustomMetadataProvider<Video>? ResolveProbeProvider(Video video)
    {
        var cached = Volatile.Read(ref _probeProvider);
        if (cached is not null)
        {
            return cached;
        }

        lock (_probeProviderLock)
        {
            if (_probeProvider is not null)
            {
                return _probeProvider;
            }

            var libraryOptions = _libraryManager.GetLibraryOptions(video);
            var resolved = _providerManager
                .GetMetadataProviders<Video>(video, libraryOptions)
                .OfType<ICustomMetadataProvider<Video>>()
                .FirstOrDefault(p => string.Equals(p.GetType().Name, "ProbeProvider", StringComparison.Ordinal));

            if (resolved is not null)
            {
                Volatile.Write(ref _probeProvider, resolved);
                _logger.LogInformation("FastSTRM: Resolved direct probe provider {Provider}", resolved.GetType().FullName);
                return resolved;
            }
        }

        if (Interlocked.Exchange(ref _probeProviderMissingLogged, 1) == 0)
        {
            _logger.LogWarning("FastSTRM: ProbeProvider not found, falling back to RefreshMetadata");
        }

        return null;
    }

    internal async Task RestoreProbeMetadataAsync(
        BaseItem item,
        ProbeMetadataSnapshot metadata,
        ChapterInfo[]? chapters)
    {
        var metadataRestored = metadata.Restore(item);

        if (chapters is { Length: > 0 })
        {
            try
            {
                _chapters.SaveChapters(item.Id, chapters);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FastSTRM: Unable to restore the chapters of {Name} after probing", LogSafe.Name(item, LogSafe.MaxLoggedLength));
            }
        }

        if (!metadataRestored)
        {
            return;
        }

        _logger.LogInformation(
            "FastSTRM: Restored the scraped metadata of {Name} after the probe overwrote it",
            LogSafe.Name(item, LogSafe.MaxLoggedLength));

        try
        {
            await _libraryManager
                .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Unable to save the restored metadata of {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
        }
    }

    private async Task<bool> ProbeIsoAsync(BaseItem item, RemoteSizeTrigger trigger, CancellationToken ct)
    {
        var now = DateTime.UtcNow.Ticks;
        if (trigger != RemoteSizeTrigger.ManualFullProbe && IsRecentlyUnsupported(item.Id, now))
        {
            _logger.LogDebug(
                "FastSTRM: Skipping the ISO probe of {Name}; the same image was recently found unsupported",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));
            return false;
        }

        if (!StrmItem.TryReadRemoteUrl(item.Path, out var url))
        {
            _logger.LogWarning(
                "FastSTRM: ISO probe skipped for {Name}; its .strm file has no usable http(s) target",
                LogSafe.Name(item, LogSafe.MaxLoggedLength));
            return false;
        }

        var name = LogSafe.Name(item, LogSafe.MaxLoggedLength);
        _logger.LogInformation("FastSTRM: Probing HTTP ISO {Name}", name);

        var result = await _isoProbe.ProbeAsync(item, url, ct).ConfigureAwait(false);
        if (result.Succeeded)
        {
            ForgetIsoUnsupported(item.Id);
            _logger.LogInformation(
                "FastSTRM: HTTP ISO probe of {Name} succeeded. Playlist={Playlist}, Duration={Duration}, Size={Size}, "
                + "Streams={Streams}, Chapters={Chapters}, RangeRequests={Requests}, BytesRead={Bytes}",
                name,
                result.PlaylistName ?? "unknown",
                result.Runtime?.ToString() ?? "unknown",
                result.SourceLength,
                result.Streams.Count,
                result.ChapterSeconds.Count,
                result.RequestCount,
                result.BytesRead);
            return true;
        }

        _logger.LogWarning(
            "FastSTRM: HTTP ISO probe of {Name} failed ({Status}): {Detail}; falling back to the remote size lookup",
            name,
            result.Status,
            result.Detail);

        if (result.Status is IsoProbeStatus.UnsupportedImage or IsoProbeStatus.RangeUnsupported)
        {
            RememberIsoUnsupported(item.Id, DateTime.UtcNow.Ticks);
        }

        return false;
    }

    private bool IsRecentlyUnsupported(Guid itemId, long now)
    {
        lock (_isoUnsupportedLock)
        {
            PruneIsoUnsupported(now);
            return _isoUnsupportedUntilUtc.TryGetValue(itemId, out var retryAfter) && now < retryAfter;
        }
    }

    private void ForgetIsoUnsupported(Guid itemId)
    {
        lock (_isoUnsupportedLock)
        {
            _isoUnsupportedUntilUtc.Remove(itemId);
        }
    }

    private void RememberIsoUnsupported(Guid itemId, long now)
    {
        lock (_isoUnsupportedLock)
        {
            PruneIsoUnsupported(now);
            if (!_isoUnsupportedUntilUtc.ContainsKey(itemId)
                && _isoUnsupportedUntilUtc.Count >= MaxIsoUnsupportedEntries)
            {
                var victim = _isoUnsupportedUntilUtc.MinBy(pair => pair.Value).Key;
                _isoUnsupportedUntilUtc.Remove(victim);
            }

            _isoUnsupportedUntilUtc[itemId] = now + IsoUnsupportedTtl.Ticks;
        }
    }

    private void PruneIsoUnsupported(long now)
    {
        foreach (var pair in _isoUnsupportedUntilUtc.ToArray())
        {
            if (pair.Value <= now)
            {
                _isoUnsupportedUntilUtc.Remove(pair.Key);
            }
        }
    }

    private async Task<long?> FillRemoteSizeAsync(
        BaseItem item,
        RemoteSizeTrigger trigger,
        CancellationToken ct)
    {
        if (!RemoteSizeTriggerPolicy.AllowsSizeFill(trigger))
        {
            return null;
        }

        try
        {
            return await _remoteSize.ResolveAsync(item, trigger, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Remote size lookup failed for {Name}", LogSafe.Name(item, LogSafe.MaxLoggedLength));
            return null;
        }
    }

    private IReadOnlyList<BaseItem> GetStrmItems(bool forceRefresh = false, CancellationToken ct = default)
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

    private void PrunePlaybackProbeAttempts(DateTime now)
    {
        if (_lastPlaybackProbeAttemptUtc.Count < MaxTrackedPlaybackAttempts)
        {
            return;
        }

        var lastPruneTicks = Interlocked.Read(ref _lastPruneUtcTicks);
        if (now.Ticks - lastPruneTicks < PruneInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPruneUtcTicks, now.Ticks, lastPruneTicks) != lastPruneTicks)
        {
            return;
        }

        var cutoff = now - PlaybackProbeRetryInterval;
        foreach (var pair in _lastPlaybackProbeAttemptUtc)
        {
            if (pair.Value < cutoff)
            {
                _lastPlaybackProbeAttemptUtc.TryRemove(pair.Key, out _);
            }
        }

        if (_lastPlaybackProbeAttemptUtc.Count < MaxTrackedPlaybackAttempts)
        {
            return;
        }

        var target = MaxTrackedPlaybackAttempts * 7 / 8;
        var overflow = _lastPlaybackProbeAttemptUtc.Count - target;
        if (overflow <= 0)
        {
            return;
        }

        foreach (var victim in _lastPlaybackProbeAttemptUtc
                     .OrderBy(pair => pair.Value)
                     .Take(overflow)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _lastPlaybackProbeAttemptUtc.TryRemove(victim, out _);
        }
    }

    private long? GetProbedRuntimeTicks(BaseItem item)
    {
        if (StrmItem.HasStreamInfo(item))
        {
            return item.RunTimeTicks;
        }

        try
        {
            var current = _libraryManager.GetItemById(item.Id);
            return current is not null && StrmItem.HasStreamInfo(current) ? current.RunTimeTicks : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to re-read {Name} after probing", LogSafe.Name(item, LogSafe.MaxLoggedLength));
            return null;
        }
    }

    private static string ReadBuildStamp()
    {
        try
        {
            var location = typeof(Plugin).Assembly.Location;
            return string.IsNullOrEmpty(location)
                ? "unknown"
                : File.GetLastWriteTimeUtc(location).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopping = true;

        _providerManager.RefreshStarted -= OnProviderRefreshStarted;
        _providerManager.RefreshCompleted -= OnProviderRefreshCompleted;
        _taskManager.TaskCompleted -= OnTaskCompleted;

        try
        {
            _shutdownCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
        }

        StopProbe();

        foreach (var pair in _playbackProbeCancellation)
        {
            if (_playbackProbeTasks.ContainsKey(pair.Key))
            {
                try
                {
                    pair.Value.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (AggregateException)
                {
                }
            }
            else if (_playbackProbeCancellation.TryRemove(pair.Key, out var orphan))
            {
                orphan.Dispose();
            }
        }

        _shutdownCts?.Dispose();
    }

    private sealed record StrmItemSnapshot(IReadOnlyList<BaseItem> Items, long UtcTicks, int Revision);

    private sealed record SummarySnapshot(int Total, int Probed, int Unprobed, int SizeMissing, long UtcTicks)
    {
        public (int Total, int Probed, int Unprobed, int SizeMissing) ToTuple()
            => (Total, Probed, Unprobed, SizeMissing);
    }

    private readonly record struct AutoProbeQueueItem(Guid ItemId, HashSet<Guid>? DiscoveredIds);
}
