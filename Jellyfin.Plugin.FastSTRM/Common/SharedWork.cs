using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.Common;

// Share only overlapping operations. A cancelled owner must not cancel other callers.
internal sealed class SharedWork<TKey, TResult> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Operation> _active = new();

    internal Task<TResult> RunAsync(TKey key, Func<Task<TResult>> run, CancellationToken token)
        => RunAsync(key, _ => run(), token);

    internal async Task<TResult> RunAsync(TKey key, Func<CancellationToken, Task<TResult>> run, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();

            Operation? current;
            bool isOwner;
            if (_active.TryGetValue(key, out current))
            {
                if (!current.TryAddWaiter())
                {
                    _active.TryRemove(new KeyValuePair<TKey, Operation>(key, current));
                    continue;
                }

                isOwner = false;
            }
            else
            {
                var mine = new Operation();
                current = _active.GetOrAdd(key, mine);
                if (ReferenceEquals(current, mine))
                {
                    isOwner = true;
                    _ = ExecuteAsync(key, mine, run);
                }
                else
                {
                    mine.DisposeUnused();
                    if (!current.TryAddWaiter())
                    {
                        _active.TryRemove(new KeyValuePair<TKey, Operation>(key, current));
                        continue;
                    }

                    isOwner = false;
                }
            }

            try
            {
                var result = await current.Task.WaitAsync(token).ConfigureAwait(false);
                current.ReleaseWaiter(cancelled: false, onAllWaitersCancelled: null);
                return result;
            }
            catch (OperationCanceledException)
            {
                current.ReleaseWaiter(
                    cancelled: token.IsCancellationRequested,
                    onAllWaitersCancelled: () => _active.TryRemove(new KeyValuePair<TKey, Operation>(key, current)));

                if (token.IsCancellationRequested)
                {
                    throw;
                }

                if (isOwner)
                {
                    current.OwnerException?.Throw();
                    throw;
                }

                // Retry after the previous owner stopped or failed.
            }
        }
    }

    private async Task ExecuteAsync(TKey key, Operation op, Func<CancellationToken, Task<TResult>> run)
    {
        try
        {
            var result = await run(op.Token).ConfigureAwait(false);
            op.CompleteResult(result);
        }
        catch (OperationCanceledException)
        {
            op.CompleteCanceled();
        }
        catch (Exception ex)
        {
            op.CompleteFailed(ex);
        }
        finally
        {
            _active.TryRemove(new KeyValuePair<TKey, Operation>(key, op));
            op.FinishRun();
        }
    }

    private sealed class Operation
    {
        private readonly TaskCompletionSource<TResult> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _cts = new();
        private readonly object _sync = new();
        private int _waiters = 1;
        private int _ctsUsers = 1;
        private bool _completed;
        private bool _cancelRequested;

        public Task<TResult> Task => _tcs.Task;

        public CancellationToken Token => _cts.Token;

        public ExceptionDispatchInfo? OwnerException { get; private set; }

        public bool TryAddWaiter()
        {
            lock (_sync)
            {
                if (_completed || _cancelRequested)
                {
                    return false;
                }

                _waiters++;
                return true;
            }
        }

        public void ReleaseWaiter(bool cancelled, Action? onAllWaitersCancelled)
        {
            var shouldCancel = false;
            lock (_sync)
            {
                _waiters--;
                if (cancelled && _waiters == 0 && !_completed && !_cancelRequested)
                {
                    _cancelRequested = true;
                    _ctsUsers++;
                    shouldCancel = true;
                }
            }

            if (!shouldCancel)
            {
                return;
            }

            onAllWaitersCancelled?.Invoke();
            try
            {
                _cts.Cancel();
            }
            finally
            {
                ReleaseCtsUser();
            }
        }

        public void CompleteResult(TResult result)
        {
            lock (_sync)
            {
                _completed = true;
            }

            _tcs.TrySetResult(result);
        }

        public void CompleteCanceled()
        {
            lock (_sync)
            {
                _completed = true;
            }

            _tcs.TrySetCanceled();
        }

        public void CompleteFailed(Exception ex)
        {
            OwnerException = ExceptionDispatchInfo.Capture(ex);
            CompleteCanceled();
        }

        public void FinishRun() => ReleaseCtsUser();

        public void DisposeUnused() => _cts.Dispose();

        private void ReleaseCtsUser()
        {
            var shouldDispose = false;
            lock (_sync)
            {
                _ctsUsers--;
                shouldDispose = _ctsUsers == 0;
            }

            if (shouldDispose)
            {
                _cts.Dispose();
            }
        }
    }
}
