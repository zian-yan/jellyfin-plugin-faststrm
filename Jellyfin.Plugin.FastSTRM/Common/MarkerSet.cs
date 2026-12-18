using System.Collections.Concurrent;
using System.Threading;

namespace FastSTRM.Common;

internal sealed class MarkerSet<TKey>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, byte> _keys = new();

    private readonly int _capacity;

    private readonly object _sync = new();

    private int _count;

    public MarkerSet(int capacity)
        => _capacity = capacity;

    public bool Mark(TKey key)
    {
        // The clear-on-capacity step and the TryAdd must be atomic: otherwise two
        // racing callers each clear and each increment, desynchronizing _count
        // from _keys and eventually preventing eviction entirely.
        lock (_sync)
        {
            if (_count >= _capacity)
            {
                _keys.Clear();
                _count = 0;
            }

            if (!_keys.TryAdd(key, 0))
            {
                return false;
            }

            _count++;
            return true;
        }
    }

    public void Forget(TKey key)
    {
        lock (_sync)
        {
            if (_keys.TryRemove(key, out _))
            {
                _count--;
            }
        }
    }
}
