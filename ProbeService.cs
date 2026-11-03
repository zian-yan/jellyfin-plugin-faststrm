using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastSTRM;

public sealed class ProbeService : IHostedService, IDisposable
{
    private const int MaxTrackedPlaybackAttempts = 4096;

    private static readonly TimeSpan ShutdownTaskTimeout = TimeSpan.FromSeconds(10);

    private const int MaxQueuedAutoProbes = 2048;

    private const int MaxLoggedNameLength = LogSafe.MaxLoggedLength;
    private const int MaxDisplayedNameLength = LogSafe.MaxDisplayedLength;

    private static readonly TimeSpan SummaryCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ProgressLogInterval = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(60);

    private readonly ILibraryManager _libraryManager;
    private readonly IDirectoryService _directoryService;
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<ProbeService> _logger;

    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _shutdownCts;
    private Task? _probeTask;
    private int _probeGeneration;
    private volatile bool _stopping;
    private readonly object _lock = new();

    private readonly object _probeGateLock = new();
    private SemaphoreSlim _probeGate = new(1, 1);
    private int _probeGateLimit = 1;
    private int _activeProbes;
    private long _lastProgressLogTicks;

    private readonly object _summaryLock = new();
    private (int Total, int Probed, int Unprobed) _summaryCache;
    private long _summaryCacheUtcTicks;
    private long _lastPruneUtcTicks;

    private readonly ConcurrentDictionary<Guid, byte> _playbackProbeInFlight = new();

    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _playbackProbeCancellation = new();

    private readonly ConcurrentDictionary<Guid, Task> _playbackProbeTasks = new();

    private readonly ConcurrentDictionary<Guid, DateTime> _lastPlaybackProbeAttemptUtc = new();

    private readonly ConcurrentDictionary<Guid, Task> _autoProbeTasks = new();

    private readonly ConcurrentDictionary<Guid, byte> _autoProbeInFlight = new();

    private static readonly TimeSpan PlaybackProbeRetryInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan[] PlaybackProbeRetryDelays =
    {
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30)
    };

    private volatile string _state = "Idle";

    private int _totalItems;
    private int _processedItems;
    private volatile string _currentItemName = string.Empty;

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

    public ProbeService(
        ILibraryManager libraryManager,
        IDirectoryService directoryService,
        ISessionManager sessionManager,
        ILogger<ProbeService> logger)
    {
        _libraryManager = libraryManager;
        _directoryService = directoryService;
        _sessionManager = sessionManager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stopping = false;

        _shutdownCts?.Dispose();
        _shutdownCts = new CancellationTokenSource();

        _libraryManager.ItemAdded -= OnItemAdded;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _libraryManager.ItemAdded += OnItemAdded;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;

        _libraryManager.ItemAdded -= OnItemAdded;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;

        try
        {
            _shutdownCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Error while cancelling pending background probes");
        }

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
        pending.AddRange(_autoProbeTasks.Values);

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

        var config = Plugin.Instance?.Configuration;
        if (config is not { EnableAutoProbe: true })
        {
            return;
        }

        var item = e.Item;
        if (!IsStrmItem(item) || HasStreamInfo(item))
        {
            return;
        }

        if (!_autoProbeInFlight.TryAdd(item.Id, 0))
        {
            return;
        }

        var pendingCount = _autoProbeTasks.Count;
        if (pendingCount >= MaxQueuedAutoProbes)
        {
            _autoProbeInFlight.TryRemove(item.Id, out _);
            _logger.LogDebug(
                "FastSTRM: Skipping auto-probe for {Name}; {Pending} probes are already pending",
                LogSafe.Name(item, MaxLoggedNameLength),
                pendingCount);
            return;
        }

        var token = _shutdownCts?.Token ?? CancellationToken.None;
        try
        {
            var task = Task.Run(() => RunAutoProbeAsync(item, token));
            _autoProbeTasks[item.Id] = task;
            if (task.IsCompleted)
            {
                _autoProbeTasks.TryRemove(item.Id, out _);
            }
        }
        catch (Exception ex)
        {
            _autoProbeInFlight.TryRemove(item.Id, out _);
            _logger.LogDebug(ex, "FastSTRM: Unable to schedule the auto-probe for {Name}", LogSafe.Name(item, MaxLoggedNameLength));
        }
    }

    private async Task RunAutoProbeAsync(BaseItem item, CancellationToken cancellationToken)
    {
        SemaphoreSlim? gate = null;
        try
        {
            gate = await AcquireProbeSlotAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("FastSTRM: Auto-probing new item {Name}", LogSafe.Name(item, MaxLoggedNameLength));
            await ProbeItemAsync(item, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("FastSTRM: Auto-probe of {Name} was cancelled", LogSafe.Name(item, MaxLoggedNameLength));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FastSTRM: Auto-probe failed for {Name}", LogSafe.Name(item, MaxLoggedNameLength));
        }
        finally
        {
            if (gate is not null)
            {
                ReleaseProbeSlot(gate);
            }

            _autoProbeInFlight.TryRemove(item.Id, out _);
            _autoProbeTasks.TryRemove(item.Id, out _);
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        if (Plugin.Instance?.Configuration.CancelBackgroundProbeOnPlaybackStop != true)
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
                LogSafe.Name(item, MaxLoggedNameLength));
            return;
        }

        if (CancelPlaybackProbe(item.Id))
        {
            _logger.LogInformation(
                "FastSTRM: Playback of {Name} stopped, cancelling its background probe",
                LogSafe.Name(item, MaxLoggedNameLength));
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
    {
        try
        {
            var stoppingSessionId = stoppingSession?.Id;
            return _sessionManager.Sessions.Any(session =>
                (stoppingSessionId is null
                    || !string.Equals(session.Id, stoppingSessionId, StringComparison.OrdinalIgnoreCase))
                && session.NowPlayingItem is not null
                && session.NowPlayingItem.Id == item.Id);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to inspect playback sessions for {Name}", LogSafe.Name(item, MaxLoggedNameLength));
            return false;
        }
    }

    private bool ShouldSkipProbeForStoppedPlayback(BaseItem item)
    {
        if (Plugin.Instance?.Configuration.CancelBackgroundProbeOnPlaybackStop != true)
        {
            return false;
        }

        try
        {
            var sessions = _sessionManager.Sessions.ToList();
            if (sessions.Count == 0)
            {
                return false;
            }

            return !sessions.Any(session =>
                session.NowPlayingItem is not null
                && session.NowPlayingItem.Id == item.Id);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to inspect playback sessions for {Name}", LogSafe.Name(item, MaxLoggedNameLength));
            return false;
        }
    }

    public const string IncrementalMode = "Incremental";

    public const string FullMode = "Full";

    public static bool TryParseMode(string? mode, out string normalized)
    {
        normalized = FullMode;
        if (string.Equals(mode, FullMode, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(mode)
            || string.Equals(mode, IncrementalMode, StringComparison.OrdinalIgnoreCase))
        {
            normalized = IncrementalMode;
            return true;
        }

        normalized = IncrementalMode;
        return false;
    }

    public (int Total, int Probed, int Unprobed) GetSummary(bool forceRefresh = false)
    {
        lock (_summaryLock)
        {
            var now = DateTime.UtcNow;
            var ageTicks = now.Ticks - _summaryCacheUtcTicks;
            if (!forceRefresh
                && _summaryCacheUtcTicks != 0
                && ageTicks >= 0
                && ageTicks < SummaryCacheTtl.Ticks)
            {
                return _summaryCache;
            }

            var items = GetStrmItems();
            var probed = items.Count(HasStreamInfo);
            _summaryCache = (items.Count, probed, items.Count - probed);
            _summaryCacheUtcTicks = now.Ticks;
            return _summaryCache;
        }
    }

    public bool StartProbe(string mode)
    {
        if (!TryParseMode(mode, out var normalizedMode))
        {
            return false;
        }

        CancellationTokenSource cts;
        int generation;
        lock (_lock)
        {
            if (State != "Idle")
            {
                return false;
            }

            State = "Running";
            Volatile.Write(ref _totalItems, 0);
            Volatile.Write(ref _processedItems, 0);
            CurrentItemName = string.Empty;

            cts = new CancellationTokenSource();
            _cts = cts;
            generation = ++_probeGeneration;
        }

        Task probeTask;
        try
        {
            probeTask = Task.Run(() => RunProbeAsync(normalizedMode, cts, generation));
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
            _logger.LogError(ex, "FastSTRM: Unable to start the probe task");
            return false;
        }

        lock (_lock)
        {
            if (generation == _probeGeneration)
            {
                _probeTask = probeTask.IsCompleted ? null : probeTask;
            }
        }

        return true;
    }

    public void StopProbe()
    {
        lock (_lock)
        {
            if (State != "Running")
            {
                return;
            }

            State = "Stopping";
            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException ex)
            {
                _logger.LogDebug(ex, "FastSTRM: Error while cancelling the probe task");
            }
        }
    }

    public void SchedulePlaybackProbe(BaseItem item, int delaySeconds)
    {
        if (_stopping || !IsStrmItem(item) || HasStreamInfo(item))
        {
            return;
        }

        if (State != "Idle")
        {
            return;
        }

        var now = DateTime.UtcNow;
        PrunePlaybackProbeAttempts(now);
        if (_lastPlaybackProbeAttemptUtc.TryGetValue(item.Id, out var lastAttempt)
            && now - lastAttempt < PlaybackProbeRetryInterval)
        {
            return;
        }

        if (!_playbackProbeInFlight.TryAdd(item.Id, 0))
        {
            return;
        }

        try
        {
            _lastPlaybackProbeAttemptUtc[item.Id] = now;

            var initialDelay = TimeSpan.FromSeconds(
                Math.Clamp(delaySeconds, 0, PluginConfiguration.MaxBackgroundProbeDelaySeconds));

            var probeCts = CancellationTokenSource.CreateLinkedTokenSource(
                _shutdownCts?.Token ?? CancellationToken.None);
            _playbackProbeCancellation[item.Id] = probeCts;

            var task = Task.Run(() => RunPlaybackProbeAsync(item, initialDelay, probeCts));
            _playbackProbeTasks[item.Id] = task;
            if (task.IsCompleted)
            {
                _playbackProbeTasks.TryRemove(item.Id, out _);
            }
        }
        catch (Exception ex)
        {
            _playbackProbeInFlight.TryRemove(item.Id, out _);
            _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);
            if (_playbackProbeCancellation.TryRemove(item.Id, out var cts))
            {
                cts.Dispose();
            }

            _logger.LogDebug(ex, "FastSTRM: Unable to schedule a background probe for {Name}", LogSafe.Name(item, MaxLoggedNameLength));
        }
    }

    private async Task RunPlaybackProbeAsync(
        BaseItem item,
        TimeSpan initialDelay,
        CancellationTokenSource probeCts)
    {
        try
        {
            var token = probeCts.Token;

            _logger.LogInformation(
                "FastSTRM: Playback started before {Name} was probed, filling in duration in the background so playback progress can be tracked",
                LogSafe.Name(item, MaxLoggedNameLength));

            _logger.LogDebug(
                "FastSTRM: Waiting {Delay}s before probing {Name} so the probe does not compete with the player opening the same stream",
                (int)initialDelay.TotalSeconds,
                LogSafe.Name(item, MaxLoggedNameLength));

            await Task.Delay(initialDelay, token).ConfigureAwait(false);

            for (var attempt = 0; ; attempt++)
            {
                if (State != "Idle")
                {
                    _logger.LogDebug(
                        "FastSTRM: Dropping background probe of {Name} because a batch probe is running",
                        LogSafe.Name(item, MaxLoggedNameLength));
                    return;
                }

                if (ShouldSkipProbeForStoppedPlayback(item))
                {
                    _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);
                    _logger.LogInformation(
                        "FastSTRM: Playback of {Name} has stopped, skipping the background probe",
                        LogSafe.Name(item, MaxLoggedNameLength));
                    return;
                }

                var gate = await AcquireProbeSlotAsync(token).ConfigureAwait(false);
                try
                {
                    await ProbeItemAsync(item, token).ConfigureAwait(false);
                }
                finally
                {
                    ReleaseProbeSlot(gate);
                }

                var probedRuntimeTicks = GetProbedRuntimeTicks(item);
                if (probedRuntimeTicks is > 0)
                {
                    _lastPlaybackProbeAttemptUtc.TryRemove(item.Id, out _);

                    _logger.LogInformation(
                        "FastSTRM: Background probe of {Name} finished (RunTimeTicks={RunTimeTicks})",
                        LogSafe.Name(item, MaxLoggedNameLength),
                        probedRuntimeTicks);
                    return;
                }

                if (attempt >= PlaybackProbeRetryDelays.Length)
                {
                    _logger.LogWarning(
                        "FastSTRM: Background probe of {Name} produced no stream info after {Attempts} attempt(s) "
                        + "(RunTimeTicks=null). Playback and progress tracking are unaffected; the next playback "
                        + "retries it, at most once every {Interval}",
                        LogSafe.Name(item, MaxLoggedNameLength),
                        attempt + 1,
                        PlaybackProbeRetryInterval);
                    return;
                }

                var retryDelay = PlaybackProbeRetryDelays[attempt];
                _logger.LogWarning(
                    "FastSTRM: Background probe of {Name} produced no stream info (RunTimeTicks=null); "
                    + "retrying in {Delay}s (retry {Retry}/{MaxRetries})",
                    LogSafe.Name(item, MaxLoggedNameLength),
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
                LogSafe.Name(item, MaxLoggedNameLength));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Background playback probe failed for {Name}", LogSafe.Name(item, MaxLoggedNameLength));
        }
        finally
        {
            _playbackProbeInFlight.TryRemove(item.Id, out _);
            _playbackProbeTasks.TryRemove(item.Id, out _);
            if (_playbackProbeCancellation.TryRemove(item.Id, out var cts))
            {
                cts.Dispose();
            }
        }
    }

    private async Task RunProbeAsync(string mode, CancellationTokenSource cts, int generation)
    {
        var ct = cts.Token;

        try
        {
            var items = GetStrmItems();
            if (string.Equals(mode, IncrementalMode, StringComparison.OrdinalIgnoreCase))
            {
                items = items.Where(i => !HasStreamInfo(i)).ToList();
            }

            lock (_lock)
            {
                if (generation == _probeGeneration)
                {
                    Volatile.Write(ref _totalItems, items.Count);
                }
            }

            var total = items.Count;
            var limit = GetConfiguredProbeLimit();
            var probeIndex = 0;
            Volatile.Write(ref _lastProgressLogTicks, 0);

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = limit,
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(items, options, async (item, token) =>
            {
                var gate = await AcquireProbeSlotAsync(token).ConfigureAwait(false);
                var name = LogSafe.Name(item, MaxDisplayedNameLength);

                try
                {
                    var index = Interlocked.Increment(ref probeIndex);
                    CurrentItemName = name;
                    LogProgress(index, total, name);

                    await ProbeItemAsync(item, token).ConfigureAwait(false);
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
                    ReleaseProbeSlot(gate);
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
        => Plugin.Instance?.Configuration.GetMaxConcurrentProbes() ?? PluginConfiguration.MinConcurrentProbes;

    private async Task<SemaphoreSlim> AcquireProbeSlotAsync(CancellationToken cancellationToken)
    {
        SemaphoreSlim gate;
        lock (_probeGateLock)
        {
            var limit = GetConfiguredProbeLimit();
            if (limit != _probeGateLimit && Volatile.Read(ref _activeProbes) == 0)
            {
                _probeGate = new SemaphoreSlim(limit, limit);
                _probeGateLimit = limit;
            }

            gate = _probeGate;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _activeProbes);
        return gate;
    }

    private void ReleaseProbeSlot(SemaphoreSlim gate)
    {
        Interlocked.Decrement(ref _activeProbes);
        gate.Release();
    }

    private async Task ProbeItemAsync(BaseItem item, CancellationToken ct)
    {
        await item.RefreshMetadata(
            new MetadataRefreshOptions(_directoryService)
            {
                EnableRemoteContentProbe = true,
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh
            },
            ct).ConfigureAwait(false);
    }

    private List<BaseItem> GetStrmItems()
    {
        return _libraryManager
            .GetItemList(new InternalItemsQuery
            {
                MediaTypes = new[] { MediaType.Video },
                Recursive = true
            })
            .Where(IsStrmItem)
            .ToList();
    }

    private static bool IsStrmItem(BaseItem item)
        => item.Path is not null
           && item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase);

    private static bool HasStreamInfo(BaseItem item)
        => item.RunTimeTicks.HasValue && item.RunTimeTicks.Value > 0;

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

        var oldestKey = Guid.Empty;
        var oldestValue = DateTime.MaxValue;
        foreach (var pair in _lastPlaybackProbeAttemptUtc)
        {
            if (pair.Value < oldestValue)
            {
                oldestValue = pair.Value;
                oldestKey = pair.Key;
            }
        }

        if (oldestKey != Guid.Empty)
        {
            _lastPlaybackProbeAttemptUtc.TryRemove(oldestKey, out _);
        }
    }

    private long? GetProbedRuntimeTicks(BaseItem item)
    {
        if (HasStreamInfo(item))
        {
            return item.RunTimeTicks;
        }

        try
        {
            var current = _libraryManager.GetItemById(item.Id);
            return current is not null && HasStreamInfo(current) ? current.RunTimeTicks : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to re-read {Name} after probing", LogSafe.Name(item, MaxLoggedNameLength));
            return null;
        }
    }

    public void Dispose()
    {
        _stopping = true;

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
}
