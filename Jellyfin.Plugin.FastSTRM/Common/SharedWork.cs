using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.Common;

// Share only overlapping operations. A cancelled owner must not cancel other callers.
internal sealed class SharedWork<TKey, TResult> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TaskCompletionSource<TResult>> _active = new();

    internal async Task<TResult> RunAsync(TKey key, Func<Task<TResult>> run, CancellationToken token)
    {
        var mine = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var current = _active.GetOrAdd(key, mine);
            if (current == mine)
            {
                try
                {
                    var result = await run().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    mine.SetResult(result);
                    return result;
                }
                finally
                {
                    _active.TryRemove(key, out _);
                    mine.TrySetCanceled();
                }
            }

            try
            {
                return await current.Task.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // Retry after the previous owner stopped or failed.
            }
        }
    }
}
