using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroHttpTransport
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private const int MaxJsonResponseBytes = 2 * 1024 * 1024;

    private const int MaxErrorPrefixBytes = 16 * 1024;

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
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestCts.CancelAfter(RequestTimeout);
            using var received = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestCts.Token)
                .ConfigureAwait(false);
            var response = await BufferResponseAsync(received, requestCts.Token).ConfigureAwait(false);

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

    private static async Task<HttpResponseMessage> BufferResponseAsync(
        HttpResponseMessage received,
        CancellationToken cancellationToken)
    {
        var truncate = (int)received.StatusCode == (int)HttpStatusCode.TooManyRequests;
        var limit = truncate
            ? MaxErrorPrefixBytes
            : MaxJsonResponseBytes;
        var buffer = new MemoryStream(Math.Min(limit, 64 * 1024));
        try
        {
            await using var stream = await received.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            var chunk = new byte[16 * 1024];
            var total = 0;
            while (true)
            {
                var wanted = Math.Min(chunk.Length, limit - total + 1);
                if (wanted <= 0)
                {
                    break;
                }

                var read = await stream.ReadAsync(chunk.AsMemory(0, wanted), cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                var remaining = limit - total;
                if (read > remaining)
                {
                    if (truncate)
                    {
                        if (remaining > 0)
                        {
                            buffer.Write(chunk, 0, remaining);
                        }

                        break;
                    }

                    throw new HttpRequestException("The response body exceeded the allowed size.");
                }

                buffer.Write(chunk, 0, read);
                total += read;
            }
        }
        catch
        {
            buffer.Dispose();
            throw;
        }

        var replacement = new HttpResponseMessage(received.StatusCode)
        {
            Version = received.Version,
            ReasonPhrase = received.ReasonPhrase,
            Content = new ByteArrayContent(buffer.GetBuffer(), 0, checked((int)buffer.Length))
        };
        foreach (var header in received.Headers)
        {
            replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var header in received.Content.Headers)
        {
            if (!string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                replacement.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        replacement.Content.Headers.ContentLength = buffer.Length;
        buffer.Dispose();
        return replacement;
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
