using System;
using System.Buffers;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

/// <summary>
/// Streams an upstream media response back to the client, one hop through Jellyfin.
/// </summary>
/// <remarks>
/// Used by the diagnostic proxy mode of the STRM 302 feature. Unlike a 302 it lets the server see (and log)
/// exactly what the client asked for — range, status, byte count, elapsed time — which is the only way to
/// diagnose a client that stalls before the first frame. All bytes pass through the server, so this mode is
/// opt-in and meant for diagnosis or for upstreams that misbehave behind a redirect.
/// </remarks>
internal sealed class StrmProxyResult : IActionResult
{
    private const int BufferSize = 81920;

    private readonly HttpResponseMessage _upstream;
    private readonly Stream? _body;
    private readonly byte[]? _firstChunk;
    private readonly ILogger _logger;
    private readonly string _name;
    private readonly string _client;
    private readonly string _method;
    private readonly string _range;
    private readonly long _timeToFirstByteMs;
    private readonly long _startedTicks;

    public StrmProxyResult(
        HttpResponseMessage upstream,
        Stream? body,
        byte[]? firstChunk,
        ILogger logger,
        string name,
        string client,
        string method,
        string range,
        long timeToFirstByteMs)
    {
        _upstream = upstream;
        _body = body;
        _firstChunk = firstChunk;
        _logger = logger;
        _name = name;
        _client = client;
        _method = method;
        _range = range;
        _timeToFirstByteMs = timeToFirstByteMs;
        _startedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var http = context.HttpContext;
        ApplyHeaders(http.Response);

        long copied = 0;

        try
        {
            if (_firstChunk is { Length: > 0 })
            {
                await http.Response.Body.WriteAsync(_firstChunk, http.RequestAborted).ConfigureAwait(false);
                copied += _firstChunk.Length;
            }

            if (_body is not null)
            {
                copied += await CopyAsync(_body, http.Response.Body, http.RequestAborted).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "FastSTRM proxy: {Method} {Name} done in {Elapsed}ms (client={Client}, range={Range}, it={Copied}B, ttfb={Ttfb}ms)",
                _method,
                _name,
                ElapsedMs(),
                LogSafe.Sanitize(_client, 48),
                _range,
                copied,
                _timeToFirstByteMs);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation(
                "FastSTRM proxy: client aborted {Name} after {Elapsed}ms ({Copied}B sent, ttfb={Ttfb}ms)",
                _name,
                ElapsedMs(),
                copied,
                _timeToFirstByteMs);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "FastSTRM proxy: streaming {Name} failed after {Elapsed}ms ({Copied}B sent, ttfb={Ttfb}ms)",
                _name,
                ElapsedMs(),
                copied,
                _timeToFirstByteMs);
        }
        finally
        {
            if (_body is not null)
            {
                await _body.DisposeAsync().ConfigureAwait(false);
            }

            _upstream.Dispose();
        }
    }

    private static async Task<long> CopyAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

        try
        {
            long total = 0;
            int read;

            while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                total += read;
            }

            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private long ElapsedMs() => (long)System.Diagnostics.Stopwatch.GetElapsedTime(_startedTicks).TotalMilliseconds;

    /// <summary>
    /// Mirrors the upstream response headers. The status code lives here (not in the filter) so that the
    /// streaming code is the single place that decides what the client sees — a 206 must never be downgraded
    /// to a 200 by a missing assignment elsewhere.
    /// </summary>
    private void ApplyHeaders(Microsoft.AspNetCore.Http.HttpResponse response)
    {
        response.StatusCode = (int)_upstream.StatusCode;
        response.ContentType = _upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

        if (_upstream.Content.Headers.ContentLength is long length)
        {
            response.ContentLength = length;
        }

        if (_upstream.Content.Headers.ContentRange is { } contentRange)
        {
            response.Headers["Content-Range"] = contentRange.ToString();
        }

        if (_upstream.Content.Headers.LastModified is { } lastModified)
        {
            response.Headers["Last-Modified"] = lastModified.ToString("R");
        }

        if (TryGetHeader("ETag", out var etag))
        {
            response.Headers["ETag"] = etag;
        }

        if (TryGetHeader("Accept-Ranges", out var acceptRanges))
        {
            response.Headers["Accept-Ranges"] = acceptRanges;
        }

        response.Headers["Cache-Control"] = "no-store";
    }

    private bool TryGetHeader(string name, out string value)
    {
        if (_upstream.Headers.TryGetValues(name, out var values)
            || _upstream.Content.Headers.TryGetValues(name, out values))
        {
            value = string.Join(",", values);
            return true;
        }

        value = string.Empty;
        return false;
    }
}
