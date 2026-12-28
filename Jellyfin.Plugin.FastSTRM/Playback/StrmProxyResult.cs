using System;
using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

internal sealed class StrmProxyResult : IActionResult, IDisposable, IAsyncDisposable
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

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    private int _disposed;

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
        long copied = 0;

        try
        {
            ApplyHeaders(http.Response);

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);

            if (_firstChunk is { Length: > 0 })
            {
                await WriteWithIdleTimeoutAsync(
                        http.Response.Body,
                        _firstChunk,
                        idle,
                        http.RequestAborted)
                    .ConfigureAwait(false);
                copied += _firstChunk.Length;
            }

            if (_body is not null)
            {
                copied += await CopyAsync(_body, http.Response.Body, idle, http.RequestAborted).ConfigureAwait(false);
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
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "FastSTRM proxy: upstream or client made no progress for {Name} after {Elapsed}ms ({Copied}B sent)",
                _name,
                ElapsedMs(),
                copied);
        }
        catch (Exception)
        {
            _logger.LogWarning(
                "FastSTRM proxy: streaming {Name} failed after {Elapsed}ms ({Copied}B sent, ttfb={Ttfb}ms)",
                _name,
                ElapsedMs(),
                copied,
                _timeToFirstByteMs);
        }
        finally
        {
            await ReleaseAsync().ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _body?.Dispose();
        }
        catch (Exception)
        {
            // The response is already ending; a disposal failure must not surface.
        }

        _upstream.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync().ConfigureAwait(false);
    }

    private async ValueTask ReleaseAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (_body is not null)
            {
                await _body.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            _logger.LogDebug("FastSTRM proxy: releasing the upstream body failed for {Name}", _name);
        }
        finally
        {
            _upstream.Dispose();
        }
    }

    private static async Task<long> CopyAsync(
        Stream source,
        Stream destination,
        CancellationTokenSource idle,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

        try
        {
            long total = 0;
            int read;

            while ((read = await ReadWithIdleTimeoutAsync(source, buffer.AsMemory(0, BufferSize), idle, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await WriteWithIdleTimeoutAsync(destination, buffer.AsMemory(0, read), idle, cancellationToken).ConfigureAwait(false);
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

    private static async Task<int> ReadWithIdleTimeoutAsync(
        Stream source,
        Memory<byte> buffer,
        CancellationTokenSource idle,
        CancellationToken cancellationToken)
    {
        idle.CancelAfter(IdleTimeout);
        try
        {
            return await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The upstream read made no progress before the idle deadline.");
        }
        finally
        {
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

    private static async Task WriteWithIdleTimeoutAsync(
        Stream destination,
        ReadOnlyMemory<byte> buffer,
        CancellationTokenSource idle,
        CancellationToken cancellationToken)
    {
        idle.CancelAfter(IdleTimeout);
        try
        {
            await destination.WriteAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The downstream write made no progress before the idle deadline.");
        }
        finally
        {
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

    private void ApplyHeaders(Microsoft.AspNetCore.Http.HttpResponse response)
    {
        response.StatusCode = (int)_upstream.StatusCode;

        // Preserve the range error and its resource size, but do not relay an
        // arbitrary upstream error page under the Jellyfin origin.
        if (_upstream.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            response.ContentLength = 0;
        }
        else
        {
            response.ContentType = _upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
            if (_upstream.Content.Headers.ContentLength is long length)
            {
                response.ContentLength = length;
            }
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
