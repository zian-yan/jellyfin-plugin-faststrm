using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using Xunit;

namespace FastSTRM.Test;

public class ProbePacingTests
{
    [Fact]
    public void ScheduleStartPrefersTheLatestOfTheThreeInputs()
    {
        var now = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

        Assert.Equal(now, ProbePacing.ScheduleStart(now, DateTime.MinValue, DateTime.MinValue));
        Assert.Equal(now.AddSeconds(5), ProbePacing.ScheduleStart(now, now.AddSeconds(5), DateTime.MinValue));
        Assert.Equal(now.AddSeconds(9), ProbePacing.ScheduleStart(now, now.AddSeconds(5), now.AddSeconds(9)));
        Assert.Equal(now.AddSeconds(12), ProbePacing.ScheduleStart(now, now.AddSeconds(12), now.AddSeconds(9)));
    }

    [Fact]
    public async Task DisabledPacingDoesNotDelayStarts()
    {
        var pacing = new ProbePacing(() => new ProbePacingSettings(0, 0, 0));
        var watch = Stopwatch.StartNew();

        for (var i = 0; i < 5; i++)
        {
            await pacing.WaitForStartSlotAsync(CancellationToken.None);
        }

        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"关闭节奏控制时不应产生等待，实际 {watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task IntervalSpacesConsecutiveStarts()
    {
        var pacing = new ProbePacing(() => new ProbePacingSettings(120, 0, 0));
        var watch = Stopwatch.StartNew();

        for (var i = 0; i < 3; i++)
        {
            await pacing.WaitForStartSlotAsync(CancellationToken.None);
        }

        watch.Stop();
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(180), $"3 次起跑至少应间隔 2 个周期，实际 {watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void BatchBoundaryTriggersPauseOncePerBatch()
    {
        var pauses = 0;
        var lastCount = 0;
        var pacing = new ProbePacing(
            () => new ProbePacingSettings(0, 2, 30),
            (seconds, count) =>
            {
                pauses++;
                lastCount = count;
                Assert.Equal(30, seconds);
            });

        for (var i = 0; i < 5; i++)
        {
            pacing.NotifyCompleted();
        }

        Assert.Equal(2, pauses);
        Assert.Equal(2, lastCount);
    }

    [Fact]
    public void BatchCooldownRequiresBothSettings()
    {
        var pauses = 0;
        var pacing = new ProbePacing(
            () => new ProbePacingSettings(0, 0, 30),
            (_, _) => pauses++);

        for (var i = 0; i < 10; i++)
        {
            pacing.NotifyCompleted();
        }

        Assert.Equal(0, pauses);

        var alsoDisabled = new ProbePacing(() => new ProbePacingSettings(0, 3, 0));
        for (var i = 0; i < 10; i++)
        {
            alsoDisabled.NotifyCompleted();
        }
    }

    [Fact]
    public async Task BatchCooldownDelaysTheNextStartUntilReset()
    {
        var pacing = new ProbePacing(() => new ProbePacingSettings(0, 1, 1));

        await pacing.WaitForStartSlotAsync(CancellationToken.None);
        pacing.NotifyCompleted();

        var watch = Stopwatch.StartNew();
        await pacing.WaitForStartSlotAsync(CancellationToken.None);
        watch.Stop();

        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(500), $"冷却期内起跑应被推迟，实际 {watch.ElapsedMilliseconds}ms");

        pacing.Reset();

        watch.Restart();
        await pacing.WaitForStartSlotAsync(CancellationToken.None);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"重置后不应继续等待，实际 {watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void ResetAlsoClearsTheBatchCounter()
    {
        var pauses = 0;
        var pacing = new ProbePacing(
            () => new ProbePacingSettings(0, 2, 30),
            (_, _) => pauses++);

        pacing.NotifyCompleted();
        pacing.Reset();
        pacing.NotifyCompleted();

        Assert.Equal(0, pauses);
    }

    [Fact]
    public async Task CancellationInterruptsTheWait()
    {
        var pacing = new ProbePacing(() => new ProbePacingSettings(5000, 0, 0));

        await pacing.WaitForStartSlotAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pacing.WaitForStartSlotAsync(cts.Token));

        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"取消应立即中断等待，实际 {watch.ElapsedMilliseconds}ms");
    }
}
