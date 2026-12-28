using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Probing;

/// <summary>
/// Owns the single background probe run state (idle/running/clearing), cancellation source,
/// progress counters and the generation guard shared by batch, single-item and cleanup runs.
/// </summary>
internal sealed class ProbeRunState
{
    private static readonly TimeSpan ProgressLogInterval = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly ILogger _logger;
    private readonly Action _resetPacing;

    private CancellationTokenSource? _cts;
    private Task? _probeTask;
    private int _probeGeneration;

    private volatile string _state = "Idle";
    private int _totalItems;
    private int _processedItems;
    private volatile string _currentItemName = string.Empty;
    private long _lastProgressLogTicks;

    public ProbeRunState(ILogger logger, Action resetPacing)
    {
        _logger = logger;
        _resetPacing = resetPacing;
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
        set => _currentItemName = value ?? string.Empty;
    }

    public Task? CurrentTask
    {
        get
        {
            lock (_lock)
            {
                return _probeTask;
            }
        }
    }

    public (string State, int Processed, int Total, string CurrentItem) GetStatus()
    {
        lock (_lock)
        {
            return (State, ProcessedItems, TotalItems, CurrentItemName);
        }
    }

    public bool StartBackground(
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
            _resetPacing();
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

    public void FinishRun(int generation, CancellationTokenSource cts)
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

    public void StopProbe()
    {
        lock (_lock)
        {
            if (State != "Running" && State != ProbeService.ClearingState)
            {
                return;
            }

            State = "Stopping";
            CancelQuietly(_cts, "FastSTRM: Error while cancelling the probe task");
        }
    }

    public void SetTotal(int generation, int total)
    {
        lock (_lock)
        {
            if (generation == _probeGeneration)
            {
                Volatile.Write(ref _totalItems, total);
            }
        }
    }

    public void ResetProgressLog()
        => Volatile.Write(ref _lastProgressLogTicks, 0);

    public void LogProgress(int index, int total, string name)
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

    public void IncrementProcessed()
        => Interlocked.Increment(ref _processedItems);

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
}
