using System;
using System.IO;
using System.Threading;

namespace FastSTRM.Probing.Iso;

/// <summary>
/// Random access to an ISO image. The contract is deliberately synchronous because
/// DiscUtils is seek driven; callers use it only on the dedicated ISO probe worker.
/// </summary>
internal interface IIsoByteSource : IDisposable
{
    long Length { get; }

    long BytesRead { get; }

    int RequestCount { get; }

    void ReadExactly(long offset, Span<byte> buffer, CancellationToken cancellationToken);
}

internal sealed class FileIsoByteSource : IIsoByteSource
{
    private readonly FileStream _stream;

    internal FileIsoByteSource(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024);
        Length = _stream.Length;
    }

    public long Length { get; }

    public long BytesRead { get; private set; }

    public int RequestCount { get; private set; }

    public void ReadExactly(long offset, Span<byte> buffer, CancellationToken cancellationToken)
    {
        if (offset < 0 || offset > Length - buffer.Length)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The ISO read falls outside the image.");
        }

        _stream.Position = offset;
        var total = 0;
        while (total < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = _stream.Read(buffer[total..]);
            if (read <= 0)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "The local ISO ended before the expected length.");
            }

            total += read;
            BytesRead += read;
        }

        RequestCount++;
    }

    public void Dispose() => _stream.Dispose();
}

internal sealed class IsoSourceStream : Stream
{
    private readonly IIsoByteSource _source;

    private readonly CancellationToken _cancellationToken;

    private long _position;

    internal IsoSourceStream(IIsoByteSource source, CancellationToken cancellationToken = default)
    {
        _source = source;
        _cancellationToken = cancellationToken;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _source.Length;

    public override long Position
    {
        get => _position;
        set
        {
            if (value < 0 || value > Length)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _position = value;
        }
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (count == 0 || _position >= Length)
        {
            return 0;
        }

        var available = (int)Math.Min(count, Length - _position);
        _source.ReadExactly(_position, buffer.AsSpan(offset, available), _cancellationToken);
        _position += available;
        return available;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (target < 0 || target > Length)
        {
            throw new IOException("Seeking outside the ISO image.");
        }

        _position = target;
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
