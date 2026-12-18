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
}
