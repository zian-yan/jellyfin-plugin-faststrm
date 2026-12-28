using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Probing.Iso;

internal interface IFfprobeRunner
{
    Task<IReadOnlyList<IsoProbeStream>> ProbeAsync(string path, CancellationToken cancellationToken);
}

internal sealed class FfprobeRunner : IFfprobeRunner
{
    private const int MaxOutputCharacters = 4 * 1024 * 1024;

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PipeDrainTimeout = TimeSpan.FromSeconds(2);

    private readonly string? _probePath;

    internal FfprobeRunner(IMediaEncoder encoder)
        : this(encoder.ProbePath)
    {
    }

    internal FfprobeRunner(string? probePath)
    {
        _probePath = probePath;
    }

    public async Task<IReadOnlyList<IsoProbeStream>> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var executable = _probePath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The server's ffprobe executable is not available.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-print_format");
        startInfo.ArgumentList.Add("json");
        startInfo.ArgumentList.Add("-show_format");
        startInfo.ArgumentList.Add("-show_streams");
        startInfo.ArgumentList.Add(path);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "ffprobe could not be started.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ProbeTimeout);
        var outputTask = ReadBoundedAsync(
            process.StandardOutput,
            MaxOutputCharacters,
            () => TryKill(process),
            limitIsFatal: true);
        var errorTask = ReadBoundedAsync(
            process.StandardError,
            300,
            static () => { },
            limitIsFatal: false);

        var canceled = false;
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = cancellationToken.IsCancellationRequested;
            timedOut = !canceled;
            TryKill(process);
        }
        catch
        {
            TryKill(process);
            await ObservePipesAsync(outputTask, errorTask).ConfigureAwait(false);
            throw;
        }

        if (canceled || cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await ObservePipesAsync(outputTask, errorTask).ConfigureAwait(false);
            throw new OperationCanceledException(cancellationToken);
        }

        if (timedOut)
        {
            TryKill(process);
            await ObservePipesAsync(outputTask, errorTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            throw new IsoProbeException(IsoProbeStatus.Timeout, "ffprobe did not finish within 30 seconds.");
        }

        if (!await ObservePipesAsync(outputTask, errorTask).ConfigureAwait(false))
        {
            TryKill(process);
            if (!await ObservePipesAsync(outputTask, errorTask).ConfigureAwait(false))
            {
                throw new IsoProbeException(IsoProbeStatus.Timeout, "ffprobe output pipes did not close after the process exited.");
            }
        }

        string output;
        string error;
        try
        {
            await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
            output = await outputTask.ConfigureAwait(false);
            error = await errorTask.ConfigureAwait(false);
        }
        catch (OutputLimitException)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "ffprobe returned more data than allowed.");
        }
        if (process.ExitCode != 0)
        {
            throw new IsoProbeException(
                IsoProbeStatus.InvalidData,
                "ffprobe could not read the Blu-ray sample: " + Short(error));
        }

        return ParseMediaStreams(output);
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        int maxCharacters,
        Action onLimitExceeded,
        bool limitIsFatal)
    {
        var buffer = new char[4096];
        var retained = new StringBuilder(Math.Min(maxCharacters, 4096));
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read <= 0)
            {
                return retained.ToString();
            }

            var remaining = maxCharacters - retained.Length;
            if (read > remaining)
            {
                if (limitIsFatal)
                {
                    onLimitExceeded();
                    throw new OutputLimitException();
                }

                if (remaining > 0)
                {
                    retained.Append(buffer, 0, remaining);
                }

                continue;
            }

            retained.Append(buffer, 0, read);
        }
    }

    private static async Task<bool> ObservePipesAsync(Task<string> output, Task<string> error)
    {
        try
        {
            await Task.WhenAll(output, error).WaitAsync(PipeDrainTimeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            // Observe eventual faults even when the pipes cannot be drained in
            // the bounded cleanup window.
            _ = Task.WhenAll(output, error).ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return false;
        }
        catch
        {
            return true;
        }
    }

    private sealed class OutputLimitException : Exception
    {
    }

    internal static IReadOnlyList<IsoProbeStream> ParseMediaStreams(string output)
    {
        using var document = JsonDocument.Parse(output);
        if (!document.RootElement.TryGetProperty("streams", out var streams)
            || streams.ValueKind != JsonValueKind.Array)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "ffprobe returned no stream list.");
        }

        var result = new List<IsoProbeStream>();
        foreach (var stream in streams.EnumerateArray())
        {
            var type = ParseType(GetString(stream, "codec_type"));
            if (type is null)
            {
                continue;
            }

            result.Add(new IsoProbeStream(ParseStream(stream, type.Value, result.Count), ParsePid(GetString(stream, "id"))));
        }

        if (result.Count == 0)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "ffprobe found no audio, video or subtitle stream in the sample.");
        }

        return result;
    }

    private static MediaStream ParseStream(JsonElement element, MediaStreamType type, int fallbackIndex)
    {
        var stream = new MediaStream
        {
            Index = GetInt(element, "index") ?? fallbackIndex,
            Type = type,
            Codec = NormalizeCodec(GetString(element, "codec_name"), type),
            CodecTag = GetString(element, "codec_tag_string"),
            Profile = GetString(element, "profile"),
            Level = GetInt(element, "level"),
            Width = GetInt(element, "width"),
            Height = GetInt(element, "height"),
            BitRate = GetInt(element, "bit_rate"),
            SampleRate = GetInt(element, "sample_rate"),
            Channels = GetInt(element, "channels"),
            ChannelLayout = GetString(element, "channel_layout"),
            BitDepth = GetInt(element, "bits_per_raw_sample") ?? GetInt(element, "bits_per_sample"),
            PixelFormat = GetString(element, "pix_fmt"),
            ColorTransfer = GetString(element, "color_transfer"),
            ColorPrimaries = GetString(element, "color_primaries"),
            ColorSpace = GetString(element, "color_space"),
            ColorRange = GetString(element, "color_range"),
            AspectRatio = GetString(element, "display_aspect_ratio"),
            IsExternal = false,
            IsExternalUrl = false
        };

        if (element.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            stream.Language = GetString(tags, "language");
            stream.Title = GetString(tags, "title");
        }

        if (element.TryGetProperty("disposition", out var disposition) && disposition.ValueKind == JsonValueKind.Object)
        {
            stream.IsDefault = GetInt(disposition, "default") == 1;
            stream.IsForced = GetInt(disposition, "forced") == 1;
        }

        return stream;
    }

    private static int? ParsePid(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var value = id.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid))
        {
            return pid;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid) ? pid : null;
    }

    private static MediaStreamType? ParseType(string? codecType)
        => codecType switch
        {
            "video" => MediaStreamType.Video,
            "audio" => MediaStreamType.Audio,
            "subtitle" => MediaStreamType.Subtitle,
            _ => null
        };

    private static string? NormalizeCodec(string? codec, MediaStreamType type)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return null;
        }

        var normalized = codec.Trim().ToLowerInvariant();
        return type switch
        {
            MediaStreamType.Subtitle when normalized == "hdmv_pgs_subtitle" => "PGSSUB",
            MediaStreamType.Subtitle when normalized == "dvd_subtitle" => "dvdsub",
            MediaStreamType.Subtitle when normalized == "subrip" => "srt",
            MediaStreamType.Subtitle when normalized == "ass" || normalized == "ssa" => "ass",
            _ => normalized
        };
    }

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static long? GetLong(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt64(out var parsed)
            ? parsed
            : null;

    private static string Short(string value)
    {
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length > 300 ? singleLine[..300] : singleLine;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
        }
    }
}
