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
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

public sealed class ProbeService : IHostedService, IDisposable
{
    private const int MaxTrackedPlaybackAttempts = 4096;

    private static readonly TimeSpan ShutdownTaskTimeout = TimeSpan.FromSeconds(10);

    private static readonly string PluginVersion =
        typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown";

    private static readonly string BuildStamp = ReadBuildStamp();

    public const string IncrementalMode = "Incremental";

    public const string FullMode = "Full";

    public const string ClearingState = "Clearing";

    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(60);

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
    private readonly ISessionManager _sessionManager;
    private readonly IChapterRepository _chapters;
    private readonly RemoteSizeService _remoteSize;
    private readonly IsoMediaProbeService _isoProbe;
    private readonly StreamInfoWriteService _streamInfoWriter;
    private readonly ILogger<ProbeService> _logger;

    private readonly ProbeRunState _runState;
    private readonly ProbeSummaryService _summary;
    private readonly AutoProbeQueueScheduler _autoScheduler;
    private readonly DetailProbeCoordinator _detailProbe;
    private readonly StreamInfoCleanupRunner _cleanupRunner;

    private readonly ConcurrencyGate _probeGate;
    private long _nextSessionCheck;
    private bool _playing;

    private readonly ProbePacing _pacing;

    private readonly ConcurrentDictionary<Guid, byte> _playbackProbeInFlight = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _playbackProbeCancellation = new();
    private readonly ConcurrentDictionary<Guid, Task> _playbackProbeTasks = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _lastPlaybackProbeAttemptUtc = new();
    private readonly SharedWork<(Guid, string?), RemoteSizeTrigger> _fullProbes = new();
    private readonly object _probeProviderLock = new();
    private ICustomMetadataProvider<Video>? _probeProvider;
    private int _probeProviderMissingLogged;
    private readonly object _isoUnsupportedLock = new();
    private readonly Dictionary<Guid, long> _isoUnsupportedUntilUtc = new();

    private volatile bool _stopping;

    private int _disposed;

    private long _lastPruneUtcTicks;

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
        _sessionManager = sessionManager;
        _probeGate = new ConcurrencyGate(GetActiveProbeLimit);
        _chapters = chapters;
        _remoteSize = remoteSize;
        _isoProbe = isoProbe;
        _streamInfoWriter = streamInfoWriter;
        _logger = logger;
        _pacing = new ProbePacing(ReadPacingSettings, OnPacingPause);
        _runState = new ProbeRunState(_logger, () => _pacing.Reset());
        _summary = new ProbeSummaryService(_libraryManager, _logger);
        _autoScheduler = new AutoProbeQueueScheduler(
            _libraryManager,
            _providerManager,
            taskManager,
            _logger,
            RunAutoProbeAsync);
        _detailProbe = new DetailProbeCoordinator(
            _libraryManager,
            _logger,
            (work, runningState, failureMessage, resetPacing, onStarted) =>
                _runState.StartBackground(work, runningState, failureMessage, resetPacing, onStarted),
            ProbeDetailCandidateAsync,
            _runState.SetTotal,
            _runState.FinishRun,
            _summary.QueueSummaryRefresh);
        _cleanupRunner = new StreamInfoCleanupRunner(
            _libraryManager,
            mediaStreams,
            _remoteSize,
            _runState,
            _summary,
            _logger);
    }

    public string State => _runState.State;

    public int TotalItems => _runState.TotalItems;

    public int ProcessedItems => _runState.ProcessedItems;

    public string CurrentItemName => _runState.CurrentItemName;

    public (string State, int Processed, int Total, string CurrentItem) GetStatus()
        => _runState.GetStatus();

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

        _autoScheduler.Start();

        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;

        _summary.QueueSummaryRefresh();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;

        _autoScheduler.Stop();

        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;

        _runState.StopProbe();

        var pending = new List<Task>();
        var batchTask = _runState.CurrentTask;
        if (batchTask is not null)
        {
            pending.Add(batchTask);
        }

        pending.AddRange(_playbackProbeTasks.Values);
        if (_autoScheduler.WorkerTask is not null)
        {
            pending.Add(_autoScheduler.WorkerTask);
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

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        _summary.Invalidate();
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

    internal static bool IsMediaLibraryRefreshTask(IScheduledTaskWorker task)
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

    internal static bool IsAutoProbeEnabled()
        => Plugin.Instance?.Configuration is { EnableAutoProbe: true };

    internal static bool IsAutoProbeCandidate(BaseItem? item, bool autoProbeEnabled, out bool runFullProbe)
    {
        runFullProbe = false;
        return item is not null
               && item.Id != Guid.Empty
               && item.MediaType == MediaType.Video
               && !item.IsVirtualItem
               && ShouldHandleNewItem(item, autoProbeEnabled, out runFullProbe);
    }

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
        => _summary.GetSummary(forceRefresh);

    public bool StartProbe(string mode)
    {
        if (!TryParseMode(mode, out var normalizedMode))
        {
            return false;
        }

        return _runState.StartBackground(
            (cts, generation) => RunProbeAsync(normalizedMode, cts, generation),
            "Running",
            "FastSTRM: Unable to start the probe task",
            resetPacing: true);
    }

    public bool StartClearStreamInfo()
        => _runState.StartBackground(
            _cleanupRunner.RunAsync,
            ClearingState,
            "FastSTRM: Unable to start the stream-info cleanup",
            resetPacing: false);

    /// <summary>
    /// Starts an admin-triggered probe that only fills in the .strm items of a single series or
    /// movie that have no stream information yet. Already probed items are never selected or
    /// touched.
    /// </summary>
    public SeriesProbeStartResult StartSeriesProbe(Guid itemId)
        => _detailProbe.Start(itemId);

    /// <summary>
    /// Returns the current single-item probe state and the live probed/unprobed counts for the
    /// series or movie. Returns null when the id does not identify an existing series or movie.
    /// </summary>
    public SeriesProbeStatus? GetSeriesProbeStatus(Guid itemId)
        => _detailProbe.GetStatus(itemId);

    public void StopProbe()
        => _runState.StopProbe();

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
                _autoScheduler.ShutdownToken);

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

            var items = _summary.GetStrmItems(forceRefresh: true, ct);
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

            _runState.SetTotal(generation, items.Count);

            var total = items.Count;
            var probeIndex = 0;
            _runState.ResetProgressLog();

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
                    _runState.CurrentItemName = name;
                    _runState.LogProgress(index, total, name);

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

                _runState.IncrementProcessed();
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
            _runState.FinishRun(generation, cts);
        }
    }

    private async Task<bool> ProbeDetailCandidateAsync(BaseItem item, CancellationToken token)
    {
        var name = LogSafe.Name(item, LogSafe.MaxDisplayedLength);
        var started = false;

        try
        {
            await WaitForProbePacingAsync(token).ConfigureAwait(false);

            using var slot = await AcquireProbeSlotAsync(token).ConfigureAwait(false);
            started = true;

            _runState.CurrentItemName = name;
            await ProbeItemAsync(item, RemoteSizeTrigger.ManualFullProbe, token).ConfigureAwait(false);
            return GetProbedRuntimeTicks(item) is > 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Single-item probe failed for {Name}, skipping", name);
            return false;
        }
        finally
        {
            if (started)
            {
                _pacing.NotifyCompleted();
            }
        }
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
            var remoteSize = await ResolveRemoteSizeWithoutPersistAsync(item, trigger, ct).ConfigureAwait(false);
            var wroteStreamInfo = await WriteStreamInfoOnlyAsync(item, remoteSize, ct).ConfigureAwait(false);
            if (!wroteStreamInfo && remoteSize is long resolvedSize)
            {
                await _remoteSize
                    .PersistResolvedSizeAsync(item, resolvedSize, ct, force: false)
                    .ConfigureAwait(false);
            }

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

    private async Task<bool> WriteStreamInfoOnlyAsync(BaseItem item, long? remoteSize, CancellationToken ct)
    {
        try
        {
            return await _streamInfoWriter.TryWriteAsync(item, remoteSize, ct).ConfigureAwait(false);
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
            return false;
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
                .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataImport, CancellationToken.None)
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

    private async Task<long?> ResolveRemoteSizeWithoutPersistAsync(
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
            return await _remoteSize.ResolveSizeWithoutPersistAsync(item, trigger, ct).ConfigureAwait(false);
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

        _autoScheduler.Dispose();

        _runState.StopProbe();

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
    }
}
