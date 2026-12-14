using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Probing.Iso;

internal sealed record IsoMergedMetadata(
    IReadOnlyList<MediaStream> Streams,
    TimeSpan Runtime,
    IReadOnlyList<double> ChapterSeconds);

/// <summary>
/// Combines technical stream data from ffprobe with presentation data from the main MPLS.
/// ffprobe keeps ownership of codec details; the playlist supplies duration, languages and
/// tracks that were declared but not reached by the bounded sample.
/// </summary>
internal static class IsoMetadataMerger
{
    internal static IsoMergedMetadata Merge(IReadOnlyList<IsoProbeStream> detected, BlurayPlaylist playlist)
    {
        var streams = detected.ToList();

        RemoveExpandedCompatibilityAudio(streams, playlist);

        ApplyPlaylistTracks(streams, playlist.Streams.Where(stream => stream.IsVideo), MediaStreamType.Video);
        ApplyPlaylistTracks(streams, playlist.Streams.Where(stream => stream.IsAudio), MediaStreamType.Audio);
        ApplyPlaylistTracks(streams, playlist.Streams.Where(stream => stream.IsSubtitle), MediaStreamType.Subtitle);

        for (var i = 0; i < streams.Count; i++)
        {
            streams[i].Stream.Index = i;
        }

        var runtime = TimeSpan.FromSeconds(Math.Max(0, playlist.TotalLengthSeconds));
        return new IsoMergedMetadata(
            streams.Select(stream => stream.Stream).ToList(),
            runtime,
            playlist.Chapters.ToArray());
    }

    private static void RemoveExpandedCompatibilityAudio(List<IsoProbeStream> streams, BlurayPlaylist playlist)
    {
        var audio = streams
            .Where(stream => stream.Stream.Type == MediaStreamType.Audio)
            .OrderBy(stream => stream.Stream.Index)
            .ToList();

        var excess = audio.Count - playlist.AudioStreamCount;
        if (excess <= 0)
        {
            return;
        }

        var removed = 0;
        for (var i = 0; i + 1 < audio.Count && removed < excess; i++)
        {
            var current = audio[i];
            var next = audio[i + 1];
            if (!IsCodec(current.Stream, "truehd") || !IsCodec(next.Stream, "ac3"))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(current.Stream.Language)
                && !string.IsNullOrEmpty(next.Stream.Language)
                && !string.Equals(current.Stream.Language, next.Stream.Language, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            streams.Remove(next);
            audio.RemoveAt(i + 1);
            removed++;
            i--;
        }
    }

    private static void ApplyPlaylistTracks(
        List<IsoProbeStream> streams,
        IEnumerable<BlurayPlaylistStream> playlistStreams,
        MediaStreamType type)
    {
        var current = streams
            .Where(stream => stream.Stream.Type == type)
            .OrderBy(stream => stream.Stream.Index)
            .ToList();
        var declared = playlistStreams.ToList();
        if (declared.Count == 0)
        {
            return;
        }

        if (current.Any(stream => stream.Pid.HasValue))
        {
            var knownPids = new HashSet<int>();
            foreach (var source in declared)
            {
                var match = current.FirstOrDefault(stream => stream.Pid == source.Pid);
                if (match is not null)
                {
                    match.Stream.Language = NormalizeLanguage(source.Language) ?? match.Stream.Language;
                    knownPids.Add(source.Pid);
                }
            }

            foreach (var source in declared)
            {
                if (!knownPids.Contains(source.Pid))
                {
                    streams.Add(new IsoProbeStream(CreateMissingStream(source, type), null));
                    knownPids.Add(source.Pid);
                }
            }

            return;
        }

        for (var i = 0; i < Math.Min(current.Count, declared.Count); i++)
        {
            current[i].Stream.Language = NormalizeLanguage(declared[i].Language) ?? current[i].Stream.Language;
        }

        for (var i = current.Count; i < declared.Count; i++)
        {
            streams.Add(new IsoProbeStream(CreateMissingStream(declared[i], type), null));
        }
    }

    private static MediaStream CreateMissingStream(BlurayPlaylistStream source, MediaStreamType type)
        => new()
        {
            Type = type,
            Codec = NormalizePlaylistCodec(source.Codec, type),
            Language = NormalizeLanguage(source.Language),
            IsDefault = false,
            IsForced = false,
            IsExternal = false,
            IsExternalUrl = false
        };

    private static string NormalizePlaylistCodec(string codec, MediaStreamType type)
    {
        var normalized = codec.Trim().ToLowerInvariant();
        if (type == MediaStreamType.Subtitle)
        {
            return normalized switch
            {
                "pgs" => "PGSSUB",
                "text" => "srt",
                _ => string.IsNullOrWhiteSpace(normalized) ? "PGSSUB" : normalized
            };
        }

        return normalized switch
        {
            "dtshd" => "dtshd",
            "dtshd_ma" => "dtshd_ma",
            "text" => "srt",
            _ => string.IsNullOrWhiteSpace(normalized) ? "unknown" : normalized
        };
    }

    private static string? NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        var trimmed = language.Trim();
        return trimmed.Equals("und", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    private static bool IsCodec(MediaStream stream, string codec)
        => string.Equals(stream.Codec, codec, StringComparison.OrdinalIgnoreCase);
}
