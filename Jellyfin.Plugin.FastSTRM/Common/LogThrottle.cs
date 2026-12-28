using System;
using System.Collections.Generic;

namespace FastSTRM.Common;

// Filters are transient. Log suppression therefore needs a bounded, shared
// time window keyed only by non-sensitive categories, never by URLs or users.
internal sealed class LogThrottle
{
    private readonly object _sync = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _seen = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _order = new();
    private readonly int _capacity;
    private readonly TimeSpan _window;

    internal LogThrottle(int capacity, TimeSpan window)
    {
        _capacity = Math.Max(1, capacity);
        _window = window > TimeSpan.Zero ? window : TimeSpan.FromSeconds(1);
    }

    internal bool Mark(string key)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            EvictExpired(now);

            if (_seen.TryGetValue(key, out var existing))
            {
                if (now - existing.Value.SeenAt < _window)
                {
                    return false;
                }

                _order.Remove(existing);
                _seen.Remove(key);
            }

            while (_order.Count >= _capacity)
            {
                var oldest = _order.First;
                if (oldest is null)
                {
                    break;
                }

                _order.RemoveFirst();
                _seen.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<Entry>(new Entry(key, now));
            _order.AddLast(node);
            _seen[key] = node;
            return true;
        }
    }

    private void EvictExpired(DateTimeOffset now)
    {
        var first = _order.First;
        while (first is not null && now - first.Value.SeenAt >= _window)
        {
            _order.RemoveFirst();
            _seen.Remove(first.Value.Key);
            first = _order.First;
        }
    }

    private readonly record struct Entry(string Key, DateTimeOffset SeenAt);
}
