using System;
using System.Threading;

namespace FastSTRM.Probing.Iso;

// One budget belongs to one logical probe, not to one HTTP source. Reopening a
// signed URL or retrying after a validator change must not make it look new.
internal sealed class IsoProbeBudget
{
    private readonly long _maxBytes;

    private readonly int _maxRequests;

    private long _bytesRead;

    private int _requestCount;

    internal IsoProbeBudget(long maxBytes, int maxRequests)
    {
        _maxBytes = Math.Max(1, maxBytes);
        _maxRequests = Math.Max(1, maxRequests);
    }

    internal long BytesRead => Interlocked.Read(ref _bytesRead);

    internal int RequestCount => Volatile.Read(ref _requestCount);

    internal long RemainingBytes => Math.Max(0, _maxBytes - BytesRead);

    internal void ReserveRequest()
    {
        while (true)
        {
            var current = Volatile.Read(ref _requestCount);
            if (current >= _maxRequests)
            {
                throw new IsoProbeException(IsoProbeStatus.BudgetExceeded, "The ISO probe exceeded its request budget.");
            }

            if (Interlocked.CompareExchange(ref _requestCount, current + 1, current) == current)
            {
                return;
            }
        }
    }

    internal int LimitRead(int wanted)
    {
        var remaining = RemainingBytes;
        if (remaining <= 0)
        {
            throw new IsoProbeException(IsoProbeStatus.BudgetExceeded, "The ISO probe exceeded its download budget.");
        }

        return (int)Math.Min(wanted, remaining);
    }

    internal void RecordRead(int count)
    {
        if (count <= 0)
        {
            return;
        }

        while (true)
        {
            var current = Interlocked.Read(ref _bytesRead);
            var next = current + count;
            if (next > _maxBytes)
            {
                throw new IsoProbeException(IsoProbeStatus.BudgetExceeded, "The ISO probe exceeded its download budget.");
            }

            if (Interlocked.CompareExchange(ref _bytesRead, next, current) == current)
            {
                return;
            }
        }
    }
}
