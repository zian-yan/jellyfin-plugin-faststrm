using System;
using System.Threading.Tasks;
using FastSTRM.Probing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public sealed class ProbeRunStateTests
{
    [Fact]
    public async Task StartBackground_RejectsConcurrentRunAndRestoresIdleAfterFinish()
    {
        var state = new ProbeRunState(NullLogger.Instance, () => { });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(state.StartBackground(
            async (cts, generation) =>
            {
                state.SetTotal(generation, 3);
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                state.IncrementProcessed();
                state.FinishRun(generation, cts);
            },
            "Running",
            "FastSTRM: test background task",
            resetPacing: false));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("Running", state.State);
        Assert.Equal(3, state.TotalItems);
        Assert.False(state.StartBackground(
            (_, _) => Task.CompletedTask,
            "Running",
            "FastSTRM: test background task",
            resetPacing: false));

        state.StopProbe();
        Assert.Equal("Stopping", state.State);

        release.SetResult();
        var task = state.CurrentTask;
        if (task is not null)
        {
            await task.WaitAsync(TimeSpan.FromSeconds(2));
        }

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (state.State != "Idle" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal("Idle", state.State);
        Assert.Equal(1, state.ProcessedItems);
        Assert.Equal(string.Empty, state.CurrentItemName);
    }

    [Fact]
    public async Task FinishRun_IgnoresStaleGeneration()
    {
        var state = new ProbeRunState(NullLogger.Instance, () => { });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(state.StartBackground(
            async (cts, generation) =>
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                state.FinishRun(generation, cts);
            },
            "Running",
            "FastSTRM: test background task",
            resetPacing: false));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using (var staleCts = new System.Threading.CancellationTokenSource())
        {
            state.FinishRun(generation: -1, staleCts);
        }

        Assert.Equal("Running", state.State);

        release.SetResult();
        var task = state.CurrentTask;
        if (task is not null)
        {
            await task.WaitAsync(TimeSpan.FromSeconds(2));
        }

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (state.State != "Idle" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal("Idle", state.State);
    }
}
