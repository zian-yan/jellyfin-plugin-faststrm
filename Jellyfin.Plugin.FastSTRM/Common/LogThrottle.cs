using System;
using System.Collections.Generic;
using System.Linq;

namespace FastSTRM.Common;

// Filters are transient. Log suppression therefore needs a bounded, shared
// time window keyed only by non-sensitive categories, never by URLs or users.
internal sealed class LogThrottle
{
    private readonly object _sync = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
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
            foreach (var expired in _seen.Where(pair => now - pair.Value >= _window)
                         .Select(pair => pair.Key)
                         .ToArray())
            {
                _seen.Remove(expired);
            }

            if (_seen.TryGetValue(key, out var seenAt) && now - seenAt < _window)
            {
                return false;
            }

            if (!_seen.ContainsKey(key) && _seen.Count >= _capacity)
            {
                var oldest = _seen.MinBy(pair => pair.Value).Key;
                _seen.Remove(oldest);
            }

            _seen[key] = now;
            return true;
        }
    }
}
