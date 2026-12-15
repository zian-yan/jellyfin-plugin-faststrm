using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroHttpTransport
{
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _paceLock = new(1, 1);
    private readonly TimeSpan _minimumRequestInterval;
    private readonly TimeSpan _maximumRetryWait;
    private DateTimeOffset _lastRequestStarted = DateTimeOffset.MinValue;

    public IntroOutroHttpTransport(
        HttpClient httpClient,
        TimeSpan minimumRequestInterval,
        TimeSpan? maximumRetryWait = null)
    {
        _httpClient = httpClient;
        _minimumRequestInterval = minimumRequestInterval;
        _maximumRetryWait = maximumRetryWait ?? TimeSpan.FromSeconds(30);
    }

    public async Task<HttpResponseMessage> SendAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            await PaceAsync(cancellationToken).ConfigureAwait(false);

            using var request = requestFactory();
            var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt >= 1)
            {
                return response;
            }

            if (response.Headers.Contains("X-UsageLimit-Reset"))
            {
                return response;
            }

            var retryWait = GetRetryWait(response) ?? TimeSpan.FromSeconds(2);
            if (retryWait > _maximumRetryWait)
            {
                return response;
            }

            response.Dispose();
            if (retryWait > TimeSpan.Zero)
            {
                await Task.Delay(retryWait, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task PaceAsync(CancellationToken cancellationToken)
    {
        if (_minimumRequestInterval <= TimeSpan.Zero)
        {
            return;
        }

        await _paceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var nextAllowed = _lastRequestStarted + _minimumRequestInterval;
            if (nextAllowed > now)
            {
                await Task.Delay(nextAllowed - now, cancellationToken).ConfigureAwait(false);
            }

            _lastRequestStarted = DateTimeOffset.UtcNow;
        }
        finally
        {
            _paceLock.Release();
        }
    }

    private static TimeSpan? GetRetryWait(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta)
        {
            return delta;
        }

        if (response.Headers.RetryAfter?.Date is { } date)
        {
            return date - DateTimeOffset.UtcNow;
        }

        if (TryGetSeconds(response.Headers, "X-RateLimit-Reset", out var rateReset))
        {
            return TimeSpan.FromSeconds(rateReset);
        }

        return TryGetSeconds(response.Headers, "X-UsageLimit-Reset", out var usageReset)
            ? TimeSpan.FromSeconds(usageReset)
            : null;
    }

    private static bool TryGetSeconds(
        System.Net.Http.Headers.HttpResponseHeaders headers,
        string name,
        out int seconds)
    {
        seconds = 0;
        if (!headers.TryGetValues(name, out var values))
        {
            return false;
        }

        foreach (var value in values)
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
            {
                return true;
            }
        }

        return false;
    }
}
