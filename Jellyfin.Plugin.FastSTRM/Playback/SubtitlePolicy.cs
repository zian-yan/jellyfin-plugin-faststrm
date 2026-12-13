using System;
using System.Collections.Generic;
using FastSTRM.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Playback;

/// <summary>
/// Per-client subtitle policy.
/// </summary>
/// <remarks>
/// Embedded subtitle extraction is expensive for remote media: Jellyfin runs ffmpeg against the remote URL
/// and ffmpeg has to demux the container up to the last subtitle packet, so the server pulls a large part of
/// the file (up to the whole file) just to hand the client a few kilobytes of text. Clients that can render
/// the subtitles themselves should use the direct-play stream; clients that keep asking the server can be
/// excluded here.
/// </remarks>
internal static class SubtitlePolicy
{
    internal readonly record struct Settings(string[] Blacklist)
    {
        internal static Settings Disabled { get; } = new(Array.Empty<string>());

        internal bool Enabled => Blacklist.Length > 0;
    }

    internal static Settings FromConfiguration(PluginConfiguration? configuration)
        => configuration is null
            ? Settings.Disabled
            : new Settings(LiveTvDirectPlay.ParseBlacklist(configuration.SubtitleStreamClientBlacklist));

    internal static bool ShouldBlock(string? client, Settings settings)
        => settings.Enabled && LiveTvDirectPlay.IsListed(client, settings.Blacklist);

    /// <summary>
    /// Removes every subtitle stream from a media source and clears its default subtitle selection, so the
    /// client is never offered a subtitle it would have to ask the server for.
    /// </summary>
    /// <returns>The number of removed streams, plus one when a default subtitle index was cleared.</returns>
    internal static int StripSubtitles(MediaSourceInfo source)
    {
        var removed = 0;

        if (source.DefaultSubtitleStreamIndex is not null)
        {
            source.DefaultSubtitleStreamIndex = null;
            removed++;
        }

        var streams = source.MediaStreams;
        if (streams is null || streams.Count == 0)
        {
            return removed;
        }

        var kept = new List<MediaStream>(streams.Count);
        var dropped = 0;

        foreach (var stream in streams)
        {
            if (stream.Type == MediaStreamType.Subtitle)
            {
                dropped++;
                continue;
            }

            kept.Add(stream);
        }

        if (dropped == 0)
        {
            return removed;
        }

        source.MediaStreams = kept;
        return removed + dropped;
    }
}
