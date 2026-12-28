using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.Common;

internal sealed class ConcurrencyGate
{
    private readonly Func<int> _limitProvider;

    private readonly object _lock = new();

    private readonly LinkedList<TaskCompletionSource<bool>> _waiters = new();

    private int _active;

    public ConcurrencyGate(Func<int> limitProvider)
        => _limitProvider = limitProvider ?? throw new ArgumentNullException(nameof(limitProvider));

    public int Active => Volatile.Read(ref _active);

    public async Task<Lease> AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<bool> waiter;
        LinkedListNode<TaskCompletionSource<bool>> node;

        lock (_lock)
        {
            var limit = Math.Max(1, _limitProvider());
            if (_active < limit)
            {
                _active++;
                return new Lease(this);
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            node = _waiters.AddLast(waiter);
        }

        try
        {
            await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Lease(this);
        }
        catch (OperationCanceledException)
        {
            bool transferred;
            lock (_lock)
            {
                if (waiter.TrySetCanceled(cancellationToken))
                {
                    if (node.List == _waiters)
                    {
                        _waiters.Remove(node);
                    }

                    transferred = false;
                }
                else
                {
                    transferred = true;
                }
            }

            if (transferred)
            {
                Release();
            }

            throw;
        }
    }

    public void Release()
    {
        lock (_lock)
        {
            if (_active > 0)
            {
                _active--;
            }

            var limit = Math.Max(1, _limitProvider());
            while (_active < limit && _waiters.First is { } first)
            {
                _waiters.RemoveFirst();
                if (first.Value.TrySetResult(true))
                {
                    _active++;
                }
            }
        }
    }

    public sealed class Lease : IDisposable
    {
        private ConcurrencyGate? _gate;

        internal Lease(ConcurrencyGate gate) => _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
