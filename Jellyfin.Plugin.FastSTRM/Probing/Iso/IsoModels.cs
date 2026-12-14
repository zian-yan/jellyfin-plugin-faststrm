using System;
using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Probing.Iso;

internal enum IsoProbeStatus
{
    Probed,
    UnsupportedImage,
    RangeUnsupported,
    ForbiddenTarget,
    Unreachable,
    InvalidData,
    ContentChanged,
    Timeout,
    Cancelled,
    BudgetExceeded
}

internal sealed class IsoProbeException : Exception
{
    internal IsoProbeException(IsoProbeStatus status, string message)
        : base(message)
    {
        Status = status;
    }

    internal IsoProbeStatus Status { get; }
}

internal sealed record IsoProbeResult(
    IsoProbeStatus Status,
    string Detail,
    string? PlaylistName,
    long? SourceLength,
    TimeSpan? Runtime,
    IReadOnlyList<MediaStream> Streams,
    IReadOnlyList<double> ChapterSeconds,
    long BytesRead,
    int RequestCount)
{
    internal bool Succeeded => Status == IsoProbeStatus.Probed;

    internal static IsoProbeResult Failed(
        IsoProbeStatus status,
        string detail,
        long bytesRead = 0,
        int requestCount = 0)
        => new(status, detail, null, null, null, Array.Empty<MediaStream>(), Array.Empty<double>(), bytesRead, requestCount);
}

internal sealed class BlurayPlaylist
{
    internal string Name { get; init; } = string.Empty;

    internal List<string> ClipFileNames { get; } = new();

    internal List<BlurayPlaylistStream> Streams { get; } = new();

    internal List<double> Chapters { get; } = new();

    internal double TotalLengthSeconds { get; set; }

    internal int VideoStreamCount { get; set; }

    internal int AudioStreamCount { get; set; }

    internal int SubtitleStreamCount { get; set; }
}

internal sealed class BlurayPlaylistStream
{
    internal int Pid { get; init; }

    internal int Order { get; set; }

    internal int StreamType { get; init; }

    internal string Codec { get; init; } = "unknown";

    internal string? Language { get; init; }

    internal bool IsVideo { get; init; }

    internal bool IsAudio { get; init; }

    internal bool IsSubtitle { get; init; }
}

/// <summary>
/// An ffprobe stream plus the container PID reported by ffprobe. The PID lets the
/// merger attach playlist languages to the correct track even when the presentation
/// order in the playlist differs from ffprobe's PID order.
/// </summary>
internal sealed record IsoProbeStream(MediaStream Stream, int? Pid);
