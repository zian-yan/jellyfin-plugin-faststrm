using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.IntroOutro;

internal static class IntroOutroDailyLimitDetector
{
    private static readonly string[] DailyLimitMarkers =
    [
        "usage_limit_exceeded",
        "usage limit",
        "daily limit",
        "daily quota",
        "quota exceeded",
        "每日",
        "今日",
        "每天"
    ];

    public static async Task<DateTimeOffset?> TryReadResetAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var hasUsageWait = TryGetHeaderWait(response.Headers, "X-UsageLimit-Reset", out var usageWait);
        var retryWait = GetExplicitRetryWait(response, now);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var dailyLimit = ContainsDailyLimitMarker(body)
            || hasUsageWait && usageWait > TimeSpan.FromMinutes(5)
            || retryWait is { } wait && wait > TimeSpan.FromMinutes(5);
        if (!dailyLimit)
        {
            return null;
        }

        if (hasUsageWait && usageWait > TimeSpan.Zero)
        {
            return ClampReset(now, usageWait);
        }

        if (retryWait is { } explicitWait && explicitWait > TimeSpan.Zero)
        {
            return ClampReset(now, explicitWait);
        }

        return NextUtcMidnight(now);
    }

    private static bool ContainsDailyLimitMarker(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return false;
        }

        foreach (var marker in DailyLimitMarkers)
        {
            if (body.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static TimeSpan? GetExplicitRetryWait(HttpResponseMessage response, DateTimeOffset now)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var wait = date - now;
            if (wait > TimeSpan.Zero)
            {
                return wait;
            }
        }

        if (TryGetHeaderWait(response.Headers, "X-RateLimit-Reset", out var rateReset)
            && rateReset > TimeSpan.Zero)
        {
            return rateReset;
        }

        return null;
    }

    private static bool TryGetHeaderWait(
        HttpResponseHeaders headers,
        string name,
        out TimeSpan wait)
    {
        wait = default;
        if (!headers.TryGetValues(name, out var values))
        {
            return false;
        }

        foreach (var value in values)
        {
            if (double.TryParse(
                    value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var seconds)
                && double.IsFinite(seconds)
                && seconds >= 0)
            {
                wait = IntroOutroHttpTransport.ConvertResetHeaderToWait(seconds, DateTimeOffset.UtcNow);
                if (wait > TimeSpan.FromDays(1))
                {
                    wait = TimeSpan.FromDays(1);
                }

                return true;
            }
        }

        return false;
    }

    private static DateTimeOffset ClampReset(DateTimeOffset now, TimeSpan wait)
    {
        if (wait > TimeSpan.FromDays(1))
        {
            wait = TimeSpan.FromDays(1);
        }

        return now + wait;
    }

    private static DateTimeOffset NextUtcMidnight(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
            .AddDays(1);
    }
}
