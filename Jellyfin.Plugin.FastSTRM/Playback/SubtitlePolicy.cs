using System;
using System.Collections.Generic;
using FastSTRM.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Playback;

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
