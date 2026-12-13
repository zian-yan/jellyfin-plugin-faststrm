using System;
using System.Collections.Generic;
using FastSTRM.Configuration;
using FastSTRM.Playback;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Xunit;

namespace FastSTRM.Test;

public class SubtitleBlockTests
{
    private static MediaSourceInfo CreateSource(params MediaStreamType[] streamTypes)
    {
        var streams = new List<MediaStream>(streamTypes.Length);

        for (var i = 0; i < streamTypes.Length; i++)
        {
            streams.Add(new MediaStream { Type = streamTypes[i], Index = i });
        }

        var subtitleIndex = streams.FindIndex(stream => stream.Type == MediaStreamType.Subtitle);

        return new MediaSourceInfo
        {
            MediaStreams = streams,
            DefaultSubtitleStreamIndex = subtitleIndex >= 0 ? subtitleIndex : (int?)null
        };
    }

    [Fact]
    public void StripSubtitles_RemovesEverySubtitleStreamAndClearsTheDefaultIndex()
    {
        var source = CreateSource(
            MediaStreamType.Video,
            MediaStreamType.Audio,
            MediaStreamType.Subtitle,
            MediaStreamType.Subtitle);

        Assert.Equal(2, source.DefaultSubtitleStreamIndex);

        var removed = SubtitlePolicy.StripSubtitles(source);

        Assert.Equal(3, removed);
        Assert.Null(source.DefaultSubtitleStreamIndex);
        Assert.Equal(2, source.MediaStreams.Count);
        Assert.DoesNotContain(source.MediaStreams, stream => stream.Type == MediaStreamType.Subtitle);
    }

    [Fact]
    public void StripSubtitles_LeavesASourceWithoutSubtitlesAlone()
    {
        var source = CreateSource(MediaStreamType.Video, MediaStreamType.Audio);

        Assert.Equal(0, SubtitlePolicy.StripSubtitles(source));
        Assert.Equal(2, source.MediaStreams.Count);
        Assert.Null(source.DefaultSubtitleStreamIndex);
    }

    [Fact]
    public void StripSubtitles_ClearsADefaultIndexEvenWhenNoSubtitleStreamIsListed()
    {
        var source = CreateSource(MediaStreamType.Video);
        source.DefaultSubtitleStreamIndex = 3;

        Assert.Equal(1, SubtitlePolicy.StripSubtitles(source));
        Assert.Null(source.DefaultSubtitleStreamIndex);
    }

    [Fact]
    public void StripSubtitles_ToleratesAnEmptyStreamList()
    {
        var source = new MediaSourceInfo
        {
            MediaStreams = Array.Empty<MediaStream>(),
            DefaultSubtitleStreamIndex = null
        };

        Assert.Equal(0, SubtitlePolicy.StripSubtitles(source));
    }

    [Fact]
    public void ShouldBlock_MatchesCaseInsensitiveSubstrings()
    {
        var settings = SubtitlePolicy.FromConfiguration(new PluginConfiguration
        {
            SubtitleStreamClientBlacklist = "Polaris Player, Infuse"
        });

        Assert.True(settings.Enabled);
        Assert.True(SubtitlePolicy.ShouldBlock("Polaris Player 5.2.8", settings));
        Assert.True(SubtitlePolicy.ShouldBlock("infuse", settings));
        Assert.False(SubtitlePolicy.ShouldBlock("Jellyfin Web", settings));
        Assert.False(SubtitlePolicy.ShouldBlock(null, settings));
    }

    [Fact]
    public void FromConfiguration_IsDisabledByDefault()
        => Assert.False(SubtitlePolicy.FromConfiguration(new PluginConfiguration()).Enabled);

    [Theory]
    [InlineData("Subtitle", "GetSubtitle", true)]
    [InlineData("Subtitle", "GetSubtitleWithTicks", true)]
    [InlineData("Subtitle", "GetSubtitlePlaylist", true)]
    [InlineData("Subtitle", "UploadSubtitle", false)]
    [InlineData("Subtitle", "DeleteSubtitle", false)]
    [InlineData("Subtitle", "SearchRemoteSubtitles", false)]
    [InlineData("Videos", "GetVideoStream", false)]
    [InlineData("Subtitle", null, false)]
    [InlineData(null, "GetSubtitle", false)]
    public void IsSubtitleStreamAction_OnlyMatchesTheByteProducingActions(string? controller, string? action, bool expected)
        => Assert.Equal(expected, SubtitleBlockFilter.IsSubtitleStreamAction(controller, action));
}
