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
    internal static IsoMergedMetadata Merge(IReadOnlyList<MediaStream> detected, BlurayPlaylist playlist)
    {
        var streams = detected.ToList();

        RemoveExpandedCompatibilityAudio(streams, playlist);

        ApplyPlaylistLanguages(streams, playlist.Streams.Where(stream => stream.IsVideo), MediaStreamType.Video);
        ApplyPlaylistLanguages(streams, playlist.Streams.Where(stream => stream.IsAudio), MediaStreamType.Audio);
        ApplyPlaylistLanguages(streams, playlist.Streams.Where(stream => stream.IsSubtitle), MediaStreamType.Subtitle);

        AddMissingStreams(streams, playlist.Streams.Where(stream => stream.IsVideo), MediaStreamType.Video);
        AddMissingStreams(streams, playlist.Streams.Where(stream => stream.IsAudio), MediaStreamType.Audio);
        AddMissingStreams(streams, playlist.Streams.Where(stream => stream.IsSubtitle), MediaStreamType.Subtitle);

        for (var i = 0; i < streams.Count; i++)
        {
            streams[i].Index = i;
        }

        var runtime = TimeSpan.FromSeconds(Math.Max(0, playlist.TotalLengthSeconds));
        return new IsoMergedMetadata(streams, runtime, playlist.Chapters.ToArray());
    }

    private static void RemoveExpandedCompatibilityAudio(List<MediaStream> streams, BlurayPlaylist playlist)
    {
        var audio = streams
            .Where(stream => stream.Type == MediaStreamType.Audio)
            .OrderBy(stream => stream.Index)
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
            if (!IsCodec(current, "truehd") || !IsCodec(next, "ac3"))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(current.Language)
                && !string.IsNullOrEmpty(next.Language)
                && !string.Equals(current.Language, next.Language, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            streams.Remove(next);
            audio.RemoveAt(i + 1);
            removed++;
            i--;
        }
    }

    private static void ApplyPlaylistLanguages(
        List<MediaStream> streams,
        IEnumerable<BlurayPlaylistStream> playlistStreams,
        MediaStreamType type)
    {
        var current = streams.Where(stream => stream.Type == type).OrderBy(stream => stream.Index).ToList();
        var declared = playlistStreams.ToList();
        for (var i = 0; i < Math.Min(current.Count, declared.Count); i++)
        {
            current[i].Language = NormalizeLanguage(declared[i].Language) ?? current[i].Language;
        }
    }

    private static void AddMissingStreams(
        List<MediaStream> streams,
        IEnumerable<BlurayPlaylistStream> playlistStreams,
        MediaStreamType type)
    {
        var currentCount = streams.Count(stream => stream.Type == type);
        var declared = playlistStreams.ToList();
        for (var i = currentCount; i < declared.Count; i++)
        {
            var source = declared[i];
            streams.Add(new MediaStream
            {
                Type = type,
                Codec = NormalizePlaylistCodec(source.Codec, type),
                Language = NormalizeLanguage(source.Language),
                IsDefault = false,
                IsForced = false,
                IsExternal = false,
                IsExternalUrl = false
            });
        }
    }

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
