using System;
using System.IO;
using System.Threading;

namespace FastSTRM.Probing.Iso;

/// <summary>
/// Builds a bounded synthetic MPEG-TS samples by taking fair prefixes of the clips in
/// main-playlist order. This is only an input to ffprobe and is always deleted.
/// </summary>
internal static class IsoProbeSampleBuilder
{
    private const int TsPacketSize = 192;

    internal static string Build(
        IsoImage image,
        string tempDirectory,
        long sampleBudget,
        CancellationToken cancellationToken,
        double startFraction = 0)
    {
        if (sampleBudget < TsPacketSize)
        {
            sampleBudget = TsPacketSize;
        }

        Directory.CreateDirectory(tempDirectory);
        var path = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N") + ".m2ts");
        FileStream? output = null;
        try
        {
            output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 64 * 1024);
            var remainingBudget = sampleBudget;
            var remainingClips = image.ClipPaths.Count;

            foreach (var clipPath in image.ClipPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (remainingClips <= 0 || remainingBudget < TsPacketSize)
                {
                    break;
                }

                var share = remainingBudget / remainingClips;
                var target = share / TsPacketSize * TsPacketSize;
                remainingClips--;

                if (target < TsPacketSize)
                {
                    continue;
                }

                try
                {
                    using var clip = image.OpenClip(clipPath);
                    if (startFraction > 0 && clip.CanSeek)
                    {
                        var start = (long)(clip.Length * Math.Clamp(startFraction, 0, 0.9));
                        start = start / TsPacketSize * TsPacketSize;
                        if (start < clip.Length)
                        {
                            clip.Position = start;
                        }
                    }

                    var copied = CopyUpTo(clip, output, target, cancellationToken);
                    remainingBudget -= copied;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (IsoProbeException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Missing optional clips must not prevent probing the clips that do exist.
                }
            }

            output.Flush();
            if (output.Length < TsPacketSize)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "No readable video sample could be built from the Blu-ray clips.");
            }

            return path;
        }
        catch
        {
            output?.Dispose();
            output = null;
            TryDelete(path);
            throw;
        }
        finally
        {
            output?.Dispose();
        }
    }

    private static long CopyUpTo(Stream input, Stream output, long byteLimit, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        var remaining = byteLimit;
        long total = 0;

        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wanted = (int)Math.Min(buffer.Length, remaining);
            var read = input.Read(buffer, 0, wanted);
            if (read <= 0)
            {
                break;
            }

            output.Write(buffer, 0, read);
            total += read;
            remaining -= read;
        }

        return total;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
        }
    }
}
