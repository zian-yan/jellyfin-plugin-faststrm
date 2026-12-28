using System;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using Xunit;

namespace FastSTRM.Test;

public class SharedWorkTests
{
    [Fact]
    public async Task SharesOnlyOverlappingWorkAndRetriesAfterOwnerCancellation()
    {
        var work = new SharedWork<int, int>();
        using var owner = new CancellationTokenSource();
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = work.RunAsync(1, () => pending.Task.WaitAsync(owner.Token), owner.Token);
        var second = work.RunAsync(1, () => Task.FromResult(2), CancellationToken.None);
        Assert.False(second.IsCompleted);
        owner.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(2, await second);
        Assert.Equal(3, await work.RunAsync(1, () => Task.FromResult(3), CancellationToken.None));
    }

    [Fact]
    public async Task CancelledOwnerDoesNotCancelSharedWorkForWaitingCaller()
    {
        var work = new SharedWork<int, int>();
        using var ownerCts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executions = 0;
        var sharedCancelled = false;

        Task<int> Execute(CancellationToken sharedCt)
        {
            Interlocked.Increment(ref executions);
            sharedCt.Register(() => sharedCancelled = true);
            started.TrySetResult();
            return gate.Task.WaitAsync(sharedCt);
        }

        var ownerTask = work.RunAsync(1, Execute, ownerCts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var waiterTask = work.RunAsync(1, Execute, CancellationToken.None);
        Assert.False(waiterTask.IsCompleted);

        ownerCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ownerTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(sharedCancelled);

        gate.SetResult(42);
        Assert.Equal(42, await waiterTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, Volatile.Read(ref executions));
    }

    [Fact]
    public async Task CancellingAllCallersCancelsSharedOperationToken()
    {
        var work = new SharedWork<int, int>();
        using var ownerCts = new CancellationTokenSource();
        using var waiterCts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sharedCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<int> Execute(CancellationToken sharedCt)
        {
            // Keep the registration alive for the whole call; disposing it from
            // this async continuation can race with CancellationTokenSource.Cancel()
            // and skip callbacks queued behind Task.Delay's own registration.
            var registration = sharedCt.Register(() => sharedCancelled.TrySetResult());
            try
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, sharedCt);
                return 1;
            }
            finally
            {
                GC.KeepAlive(registration);
            }
        }

        var ownerTask = work.RunAsync(1, Execute, ownerCts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var waiterTask = work.RunAsync(1, Execute, waiterCts.Token);

        ownerCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ownerTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(sharedCancelled.Task.IsCompleted);

        waiterCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiterTask.WaitAsync(TimeSpan.FromSeconds(2)));
        await sharedCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task CompletedResultIsDeliveredToWaiterEvenIfOwnerWasCancelled()
    {
        var work = new SharedWork<int, int>();
        using var ownerCts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<int> Execute(CancellationToken sharedCt)
        {
            started.TrySetResult();
            return await release.Task.ConfigureAwait(false);
        }

        var ownerTask = work.RunAsync(1, Execute, ownerCts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var waiterTask = work.RunAsync(1, Execute, CancellationToken.None);

        ownerCts.Cancel();
        release.SetResult(99);

        try
        {
            await ownerTask.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (OperationCanceledException)
        {
        }

        Assert.Equal(99, await waiterTask.WaitAsync(TimeSpan.FromSeconds(2)));
    }
}
