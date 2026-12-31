using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;

namespace FastSTRM.Ratings.Core;

public sealed class RequestThrottle
{
    private const int WindowMs = 60_000;

    private const int SweepIntervalCalls = 512;

    private const int BucketTtlMs = 180_000;

    public const int DefaultMaxTrackedClients = 10_000;

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly int _maxTrackedClients;
    private int _callsSinceSweep;
    private int _pruning;

    public RequestThrottle(int maxTrackedClients = DefaultMaxTrackedClients)
    {
        _maxTrackedClients = Math.Max(16, maxTrackedClients);
    }

    private sealed class Bucket
    {
        public long WindowStart;
        public int Count;
        public long LastSeen;
    }

    public int TrackedClients => _buckets.Count;

    public bool TryAcquire(string key, int limitPerMinute, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        if (limitPerMinute <= 0)
        {
            return true;
        }

        var now = Environment.TickCount64;
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket { WindowStart = now, LastSeen = now });

        lock (bucket)
        {
            if (now - bucket.WindowStart >= WindowMs)
            {
                bucket.WindowStart = now;
                bucket.Count = 0;
            }

            Volatile.Write(ref bucket.LastSeen, now);
            bucket.Count++;

            if (bucket.Count > limitPerMinute)
            {
                var remainingMs = WindowMs - (now - bucket.WindowStart);
                retryAfterSeconds = (int)Math.Max(1, remainingMs / 1000 + 1);
                SweepIfNeeded(now);
                return false;
            }
        }

        SweepIfNeeded(now);
        return true;
    }

    public int Prune()
    {
        return PruneInternal(Environment.TickCount64);
    }

    private void SweepIfNeeded(long now)
    {
        var overCapacity = _buckets.Count > _maxTrackedClients;
        if (!overCapacity && Interlocked.Increment(ref _callsSinceSweep) < SweepIntervalCalls)
        {
            return;
        }

        Interlocked.Exchange(ref _callsSinceSweep, 0);
        PruneInternal(now);
    }

    private int PruneInternal(long now)
    {
        if (Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
        {
            return 0;
        }

        try
        {
            var removed = 0;
            foreach (var pair in _buckets)
            {
                if (now - Volatile.Read(ref pair.Value.LastSeen) > BucketTtlMs
                    && _buckets.TryRemove(pair.Key, out _))
                {
                    removed++;
                }
            }

            var target = Math.Max(1, (int)(_maxTrackedClients * 0.9));
            var overflow = _buckets.Count - target;
            if (_buckets.Count > _maxTrackedClients && overflow > 0)
            {
                foreach (var item in _buckets
                    .Select(pair => (pair.Key, LastSeen: Volatile.Read(ref pair.Value.LastSeen)))
                    .OrderBy(pair => pair.LastSeen)
                    .Take(overflow)
                    .ToArray())
                {
                    if (_buckets.TryRemove(item.Key, out _))
                    {
                        removed++;
                    }
                }
            }

            return removed;
        }
        finally
        {
            Volatile.Write(ref _pruning, 0);
        }
    }
}
