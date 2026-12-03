using System;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.Common;

internal readonly record struct ProbePacingSettings(int IntervalMs, int BatchSize, int BatchPauseSeconds);

internal sealed class ProbePacing
{
    private readonly Func<ProbePacingSettings> _settingsProvider;

    private readonly Action<int, int>? _onPause;

    private readonly object _lock = new();

    private DateTime _nextStartUtc = DateTime.MinValue;

    private DateTime _pausedUntilUtc = DateTime.MinValue;

    private int _completed;

    public ProbePacing(Func<ProbePacingSettings> settingsProvider, Action<int, int>? onPause = null)
    {
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _onPause = onPause;
    }

    public async Task WaitForStartSlotAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(0, _settingsProvider().IntervalMs));

        DateTime schedule;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            schedule = ScheduleStart(now, _nextStartUtc, _pausedUntilUtc);
            _nextStartUtc = schedule + interval;
        }

        var delay = schedule - DateTime.UtcNow;
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    public void NotifyCompleted()
    {
        var settings = _settingsProvider();
        if (settings.BatchSize <= 0 || settings.BatchPauseSeconds <= 0)
        {
            return;
        }

        if (Interlocked.Increment(ref _completed) % settings.BatchSize != 0)
        {
            return;
        }

        var until = DateTime.UtcNow.AddSeconds(settings.BatchPauseSeconds);
        lock (_lock)
        {
            if (until > _pausedUntilUtc)
            {
                _pausedUntilUtc = until;
            }
        }

        _onPause?.Invoke(settings.BatchPauseSeconds, settings.BatchSize);
    }

    public void Reset()
    {
        lock (_lock)
        {
            _nextStartUtc = DateTime.MinValue;
            _pausedUntilUtc = DateTime.MinValue;
        }

        Interlocked.Exchange(ref _completed, 0);
    }

    internal static DateTime ScheduleStart(DateTime nowUtc, DateTime nextStartUtc, DateTime pausedUntilUtc)
    {
        var latest = nextStartUtc;
        if (pausedUntilUtc > latest)
        {
            latest = pausedUntilUtc;
        }

        if (nowUtc > latest)
        {
            latest = nowUtc;
        }

        return latest;
    }
}
