using System;
using System.Collections.Generic;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroSourceQuota
{
    private readonly object _sync = new();
    private readonly Dictionary<IntroOutroDataSource, DateTimeOffset> _resetAt = new();

    public bool IsReached(IntroOutroDataSource source, DateTimeOffset? now = null)
    {
        lock (_sync)
        {
            return _resetAt.TryGetValue(source, out var resetAt)
                && resetAt > (now ?? DateTimeOffset.UtcNow);
        }
    }

    public IntroOutroSources GetReachedSources(DateTimeOffset? now = null)
    {
        var current = now ?? DateTimeOffset.UtcNow;
        var sources = IntroOutroSources.None;
        lock (_sync)
        {
            foreach (var pair in _resetAt)
            {
                if (pair.Value > current)
                {
                    sources |= pair.Key switch
                    {
                        IntroOutroDataSource.TheIntroDb => IntroOutroSources.TheIntroDb,
                        IntroOutroDataSource.TheOtherDb => IntroOutroSources.TheOtherDb,
                        IntroOutroDataSource.IntroDb => IntroOutroSources.IntroDb,
                        _ => IntroOutroSources.None
                    };
                }
            }
        }

        return sources;
    }

    public bool MarkReached(
        IntroOutroDataSource source,
        DateTimeOffset resetAt,
        DateTimeOffset? now = null)
    {
        var current = now ?? DateTimeOffset.UtcNow;
        if (resetAt <= current)
        {
            return false;
        }

        lock (_sync)
        {
            if (_resetAt.TryGetValue(source, out var existing) && existing >= resetAt)
            {
                return false;
            }

            _resetAt[source] = resetAt;
            return true;
        }
    }
}
