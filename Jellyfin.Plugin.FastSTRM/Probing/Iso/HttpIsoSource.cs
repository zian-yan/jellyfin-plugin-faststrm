using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using FastSTRM.Probing;

namespace FastSTRM.Probing.Iso;

/// <summary>
/// Random-access ISO source backed by HTTP byte ranges. Every block is fetched with a
/// conditional range request and validated against the length and validator that were
/// observed when the probe opened the image.
/// </summary>
internal sealed class HttpIsoSource : IIsoByteSource
{
    private const int MaxRedirects = 4;

    private const int MaxRetries = 2;

    private const int MaxCachedBlocks = 32;

    /// <summary>
    /// Some gateways answer a one-byte range (0-0) with a full "200 OK" and only
    /// switch to 206 for a normal-sized range. Probe with a real prefix instead.
    /// </summary>
    private const int InitialProbeBytes = 1024;

    private readonly HttpClient _client;

    private readonly Uri _originalUri;

    private readonly bool _allowPrivate;

    private readonly int _blockSize;

    private readonly long _maxBytes;

    private readonly int _maxRequests;

    private readonly TimeSpan _requestTimeout;

    private readonly Dictionary<long, byte[]> _blocks = new();

    private readonly Queue<long> _blockOrder = new();

    private long _length;

    private Uri _finalUri;

    private string? _etag;

    private string? _lastModified;

    private bool _hasValidator;

    private bool _opened;

    private Uri? _lastValidatedUri;

    private long _bytesRead;

    private int _requestCount;

    internal HttpIsoSource(
        Uri originalUri,
        HttpClient client,
        bool allowPrivate,
        int blockSize,
        long maxBytes,
        int maxRequests,
        TimeSpan requestTimeout,
        CancellationToken cancellationToken = default)
    {
        _originalUri = originalUri;
        _client = client;
        _allowPrivate = allowPrivate;
        _blockSize = Math.Max(16 * 1024, blockSize);
        _maxBytes = Math.Max(_blockSize, maxBytes);
        _maxRequests = Math.Max(8, maxRequests);
        _requestTimeout = requestTimeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(15) : requestTimeout;
        _finalUri = originalUri;

        var opened = OpenCore(originalUri, cancellationToken);
        _length = opened.Length;
        _finalUri = opened.FinalUri;
        _etag = opened.ETag;
        _lastModified = opened.LastModified;
        _hasValidator = opened.HasValidator;
        _opened = true;
    }

    public long Length => _length;

    public long BytesRead => _bytesRead;

    public int RequestCount => _requestCount;

    internal string? ETag => _etag;

    internal string? LastModified => _lastModified;

    public void ReadExactly(long offset, Span<byte> buffer, CancellationToken cancellationToken)
    {
        if (!_opened)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The HTTP ISO source is not open.");
        }

        if (offset < 0 || offset > _length - buffer.Length)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The ISO read falls outside the image.");
        }

        var position = offset;
        var remaining = buffer.Length;
        var target = 0;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blockStart = position / _blockSize * _blockSize;
            var block = GetBlock(blockStart, cancellationToken);
            var blockOffset = (int)(position - blockStart);
            if (blockOffset < 0 || blockOffset >= block.Length)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "The HTTP ISO block cache returned an invalid block.");
            }

            var available = Math.Min(block.Length - blockOffset, remaining);
            block.AsSpan(blockOffset, available).CopyTo(buffer.Slice(target, available));
            position += available;
            target += available;
            remaining -= available;
        }
    }

    public void Dispose()
    {
        _blocks.Clear();
        _blockOrder.Clear();
    }

    private byte[] GetBlock(long blockStart, CancellationToken cancellationToken)
    {
        if (_blocks.TryGetValue(blockStart, out var cached))
        {
            return cached;
        }

        var length = (int)Math.Min(_blockSize, _length - blockStart);
        var block = new byte[length];
        var filled = 0;

        while (filled < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wantedStart = blockStart + filled;
            var wantedEnd = blockStart + length - 1;
            using var response = SendRangeWithRetry(wantedStart, wantedEnd, cancellationToken);
            var range = response.Content.Headers.ContentRange;
            if (range is null || !range.From.HasValue || !range.To.HasValue || !range.Length.HasValue)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "A range response did not contain a complete Content-Range.");
            }

            if (range.Length.Value != _length)
            {
                throw new IsoProbeException(IsoProbeStatus.ContentChanged, "The ISO length changed during probing.");
            }

            if (range.From.Value != wantedStart || range.To.Value < range.From.Value || range.To.Value > wantedEnd)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "A range response returned a different byte range than requested.");
            }

            ValidateValidator(response);
            var partLength = checked((int)(range.To.Value - range.From.Value + 1));
            ReadResponseBytes(response, block.AsSpan(filled, partLength), cancellationToken);
            filled += partLength;
        }

        if (_blocks.Count >= MaxCachedBlocks)
        {
            while (_blockOrder.Count > 0 && _blocks.Count >= MaxCachedBlocks)
            {
                var victim = _blockOrder.Dequeue();
                _blocks.Remove(victim);
            }
        }

        _blocks[blockStart] = block;
        _blockOrder.Enqueue(blockStart);
        return block;
    }

    private HttpResponseMessage SendRangeWithRetry(long start, long end, CancellationToken cancellationToken)
    {
        var refreshed = 0;
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureRequestBudget();

            var response = SendRangeOnce(start, end, cancellationToken);
            var status = response.StatusCode;

            if (status == HttpStatusCode.PartialContent)
            {
                return response;
            }

            if (status == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                throw new IsoProbeException(IsoProbeStatus.ContentChanged, "The server rejected the requested range.");
            }

            if (status == HttpStatusCode.Unauthorized
                || status == HttpStatusCode.Forbidden
                || status == HttpStatusCode.Gone)
            {
                response.Dispose();
                if (refreshed == 0 && RefreshFromOriginal(cancellationToken))
                {
                    refreshed++;
                    attempt--;
                    continue;
                }

                throw new IsoProbeException(
                    IsoProbeStatus.Unreachable,
                    $"The server answered HTTP {(int)status}; the signed address may have expired.");
            }

            if (status == HttpStatusCode.OK)
            {
                response.Dispose();
                throw new IsoProbeException(
                    IsoProbeStatus.ContentChanged,
                    "The server ignored the byte range, so the image cannot be read consistently.");
            }

            if (IsTransient(status) && attempt < MaxRetries)
            {
                var delay = GetRetryDelay(response, attempt);
                response.Dispose();
                Wait(delay, cancellationToken);
                continue;
            }

            var detail = DescribeStatus(response);
            response.Dispose();
            if (IsTransient(status))
            {
                throw new IsoProbeException(IsoProbeStatus.Timeout, $"A range request failed after retries ({detail}).");
            }

            throw new IsoProbeException(IsoProbeStatus.Unreachable, $"A range request failed ({detail}).");
        }
    }

    private HttpResponseMessage SendRangeOnce(long start, long end, CancellationToken cancellationToken)
    {
        var current = _finalUri;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            EnsureRequestBudget();
            EnsureTargetAllowed(current, cancellationToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_requestTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Range = new RangeHeaderValue(start, end);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (_hasValidator)
            {
                if (!string.IsNullOrEmpty(_etag))
                {
                    request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue(_etag, isWeak: false));
                }
                else if (!string.IsNullOrEmpty(_lastModified) && DateTimeOffset.TryParse(
                             _lastModified,
                             CultureInfo.InvariantCulture,
                             DateTimeStyles.AssumeUniversal,
                             out var lastModified))
                {
                    request.Headers.IfRange = new RangeConditionHeaderValue(lastModified);
                }
            }

            HttpResponseMessage response;
            try
            {
                Interlocked.Increment(ref _requestCount);
                response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IsoProbeException(IsoProbeStatus.Timeout, "A range request timed out.");
            }
            catch (HttpRequestException)
            {
                throw new IsoProbeException(IsoProbeStatus.Unreachable, "A range request could not be completed.");
            }

            if (IsRedirect(response.StatusCode))
            {
                var location = response.Headers.Location;
                var status = response.StatusCode;
                response.Dispose();

                if (location is null)
                {
                    throw new IsoProbeException(IsoProbeStatus.Unreachable, "A redirect had no Location header.");
                }

                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!StreamHttpTransport.IsHttpScheme(next))
                {
                    throw new IsoProbeException(IsoProbeStatus.ForbiddenTarget, "A redirect left the HTTP(S) scheme.");
                }

                current = next;
                _finalUri = next;
                continue;
            }

            if (response.Content.Headers.ContentEncoding.Count > 0
                && response.Content.Headers.ContentEncoding.Any(value => !string.Equals(value, "identity", StringComparison.OrdinalIgnoreCase)))
            {
                response.Dispose();
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "The server compressed a byte-range response.");
            }

            if (IsHtml(response))
            {
                response.Dispose();
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "The HTTP target returned an HTML page instead of an ISO image.");
            }

            return response;
        }

        throw new IsoProbeException(IsoProbeStatus.Unreachable, "More than four redirects were returned.");
    }

    private OpenedImage OpenCore(Uri original, CancellationToken cancellationToken)
    {
        var current = original;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            EnsureTargetAllowed(current, cancellationToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_requestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Range = new RangeHeaderValue(0, InitialProbeBytes - 1);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

            HttpResponseMessage response;
            try
            {
                Interlocked.Increment(ref _requestCount);
                response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IsoProbeException(IsoProbeStatus.Timeout, "The initial range request timed out.");
            }
            catch (HttpRequestException)
            {
                throw new IsoProbeException(IsoProbeStatus.Unreachable, "The ISO could not be reached.");
            }

            using (response)
            {
                if (IsRedirect(response.StatusCode))
                {
                    var location = response.Headers.Location;
                    if (location is null)
                    {
                        throw new IsoProbeException(IsoProbeStatus.Unreachable, "A redirect had no Location header.");
                    }

                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (!StreamHttpTransport.IsHttpScheme(next))
                    {
                        throw new IsoProbeException(IsoProbeStatus.ForbiddenTarget, "A redirect left the HTTP(S) scheme.");
                    }

                    current = next;
                    continue;
                }

                if (response.Content.Headers.ContentEncoding.Count > 0
                    && response.Content.Headers.ContentEncoding.Any(value => !string.Equals(value, "identity", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new IsoProbeException(IsoProbeStatus.InvalidData, "The server compressed the ISO range response.");
                }

                if (IsHtml(response))
                {
                    throw new IsoProbeException(IsoProbeStatus.InvalidData, "The HTTP target returned an HTML page instead of an ISO image.");
                }

                if (response.StatusCode == HttpStatusCode.OK)
                {
                    throw new IsoProbeException(
                        IsoProbeStatus.RangeUnsupported,
                        "The server ignores byte ranges; downloading the whole ISO is not allowed.");
                }

                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new IsoProbeException(
                        IsoProbeStatus.Unreachable,
                        "The ISO source answered " + DescribeStatus(response) + ".");
                }

                var range = response.Content.Headers.ContentRange;
                if (range is null
                    || !range.HasRange
                    || !range.From.HasValue
                    || range.From.Value != 0
                    || !range.Length.HasValue
                    || range.Length.Value <= 0)
                {
                    throw new IsoProbeException(
                        IsoProbeStatus.RangeUnsupported,
                        "The server did not return a complete Content-Range for the ISO.");
                }

                var etag = response.Headers.ETag is { IsWeak: false } strong ? strong.Tag : null;
                string? lastModified = null;
                if (etag is null)
                {
                    lastModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture);
                    if (lastModified is null && response.Headers.TryGetValues("Last-Modified", out var values))
                    {
                        lastModified = values.FirstOrDefault();
                    }
                }

                return new OpenedImage(range.Length.Value, current, etag, lastModified, etag is not null || lastModified is not null);
            }
        }

        throw new IsoProbeException(IsoProbeStatus.Unreachable, "More than four redirects were returned.");
    }

    private bool RefreshFromOriginal(CancellationToken cancellationToken)
    {
        if (_finalUri == _originalUri)
        {
            // The original URL failed too; an extra open would just repeat the same 401/403.
            return false;
        }

        try
        {
            var opened = OpenCore(_originalUri, cancellationToken);
            if (opened.Length != _length)
            {
                throw new IsoProbeException(IsoProbeStatus.ContentChanged, "The ISO changed when its signed address was refreshed.");
            }

            _finalUri = opened.FinalUri;
            _etag = opened.ETag;
            _lastModified = opened.LastModified;
            _hasValidator = opened.HasValidator;
            _blocks.Clear();
            _blockOrder.Clear();
            return true;
        }
        catch (IsoProbeException)
        {
            throw;
        }
    }

    private void ValidateValidator(HttpResponseMessage response)
    {
        if (_etag is not null)
        {
            if (response.Headers.ETag is { } currentEtag
                && !string.Equals(currentEtag.Tag, _etag, StringComparison.Ordinal))
            {
                throw new IsoProbeException(IsoProbeStatus.ContentChanged, "The ISO ETag changed during probing.");
            }

            return;
        }

        if (_lastModified is not null
            && response.Content.Headers.LastModified is { } modified
            && !string.Equals(modified.ToString("R", CultureInfo.InvariantCulture), _lastModified, StringComparison.Ordinal))
        {
            throw new IsoProbeException(IsoProbeStatus.ContentChanged, "The ISO Last-Modified value changed during probing.");
        }
    }

    private void ReadResponseBytes(HttpResponseMessage response, Span<byte> destination, CancellationToken cancellationToken)
    {
        if (_bytesRead + destination.Length > _maxBytes)
        {
            throw new IsoProbeException(IsoProbeStatus.BudgetExceeded, "The ISO probe exceeded its download budget.");
        }

        if (response.Content.Headers.ContentLength is long contentLength && contentLength != destination.Length)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The range response body does not match its Content-Range.");
        }

        using var stream = response.Content.ReadAsStream();
        var total = 0;
        while (total < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(destination[total..]);
            if (read <= 0)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "The range response ended before the requested bytes.");
            }

            total += read;
            _bytesRead += read;
            if (_bytesRead > _maxBytes)
            {
                throw new IsoProbeException(IsoProbeStatus.BudgetExceeded, "The ISO probe exceeded its download budget.");
            }
        }
    }

    private void EnsureRequestBudget()
    {
        if (_requestCount >= _maxRequests)
        {
            throw new IsoProbeException(IsoProbeStatus.BudgetExceeded, "The ISO probe exceeded its request budget.");
        }
    }

    private void EnsureTargetAllowed(Uri uri, CancellationToken cancellationToken)
    {
        if (_lastValidatedUri is not null && _lastValidatedUri == uri)
        {
            return;
        }

        try
        {
            var allowed = StreamHttpTransport
                .IsTargetAllowedAsync(uri, _allowPrivate, cancellationToken)
                .GetAwaiter()
                .GetResult();
            if (!allowed)
            {
                throw new IsoProbeException(
                    IsoProbeStatus.ForbiddenTarget,
                    "The ISO target address is not allowed by the private-network setting.");
            }

            _lastValidatedUri = uri;
        }
        catch (IsoProbeException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new IsoProbeException(IsoProbeStatus.ForbiddenTarget, "The ISO target address could not be verified: " + ex.Message);
        }
    }

    private static bool IsRedirect(HttpStatusCode status)
        => status is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Redirect
            or HttpStatusCode.RedirectMethod
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static bool IsHtml(HttpResponseMessage response)
        => string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);

    private static string DescribeStatus(HttpResponseMessage response)
        => $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".Trim();

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is TimeSpan delta && delta > TimeSpan.Zero)
        {
            return delta > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delta;
        }

        return TimeSpan.FromMilliseconds(250 * (attempt + 1));
    }

    private static void Wait(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay > TimeSpan.Zero && cancellationToken.WaitHandle.WaitOne(delay))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private sealed record OpenedImage(long Length, Uri FinalUri, string? ETag, string? LastModified, bool HasValidator);
}
