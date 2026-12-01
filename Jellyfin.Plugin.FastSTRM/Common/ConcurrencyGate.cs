using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.Common;

internal sealed class ConcurrencyGate
{
    private readonly Func<int> _limitProvider;

    private readonly object _lock = new();

    private readonly Queue<TaskCompletionSource<bool>> _waiters = new();

    private int _active;

    public ConcurrencyGate(Func<int> limitProvider)
        => _limitProvider = limitProvider ?? throw new ArgumentNullException(nameof(limitProvider));

    public int Active => Volatile.Read(ref _active);

    public async Task<Lease> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TaskCompletionSource<bool> waiter;

            lock (_lock)
            {
                var limit = Math.Max(1, _limitProvider());
                if (_active < limit)
                {
                    _active++;
                    return new Lease(this);
                }

                waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue(waiter);
            }

            try
            {
                await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                waiter.TrySetCanceled();
                throw;
            }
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

            while (_waiters.Count > 0)
            {
                if (_waiters.Dequeue().TrySetResult(true))
                {
                    break;
                }
            }
        }
    }

    public readonly struct Lease : IDisposable
    {
        private readonly ConcurrencyGate _gate;

        internal Lease(ConcurrencyGate gate) => _gate = gate;

        public void Dispose() => _gate.Release();
    }
}
