using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using FastSTRM.Privacy;
using MediaBrowser.Controller.Entities;
using Xunit;

namespace FastSTRM.Test;

public sealed class StrmPathJsonRedactorTests
{
    private const string SourceUrl = "https://host/library/Season%201/episode.mkv?token=secret";

    [Fact]
    public void RedactsOnlyStrmItemAndMediaSourcePaths()
    {
        var itemId = Guid.NewGuid();
        var item = CreateStrmItem(itemId);
        var redactor = new StrmPathJsonRedactor(id => id == itemId ? item : null);
        var json = new JsonObject
        {
            ["Id"] = itemId.ToString(),
            ["Path"] = "/library/Show/Season 1/episode.strm",
            ["MediaSources"] = new JsonArray(new JsonObject
            {
                ["Id"] = itemId.ToString(),
                ["Path"] = SourceUrl,
                ["MediaStreams"] = new JsonArray(new JsonObject
                {
                    ["Path"] = "https://host/subtitles/episode.srt"
                })
            }),
            ["MediaStreams"] = new JsonArray(new JsonObject
            {
                ["Path"] = "https://other-host/external/episode.srt"
            })
        };

        Assert.True(redactor.Redact(json, null));

        Assert.Equal("episode.strm", (string)json["Path"]!);
        Assert.Equal("episode.mkv", (string)json["MediaSources"]![0]!["Path"]!);
        Assert.Equal(
            "episode.srt",
            (string)json["MediaSources"]![0]!["MediaStreams"]![0]!["Path"]!);
        Assert.Equal(
            "episode.srt",
            (string)json["MediaStreams"]![0]!["Path"]!);
    }

    [Fact]
    public void LeavesNonStrmItemUntouched()
    {
        var itemId = Guid.NewGuid();
        var item = new Video { Id = itemId, Path = "/media/movies/Movie.mkv" };
        var redactor = new StrmPathJsonRedactor(id => id == itemId ? item : null);
        var json = new JsonObject
        {
            ["Id"] = itemId.ToString(),
            ["Path"] = "/media/movies/Movie.mkv",
            ["MediaSources"] = new JsonArray(new JsonObject
            {
                ["Id"] = itemId.ToString(),
                ["Path"] = "https://cdn.example/Movie.mkv"
            })
        };

        Assert.False(redactor.Redact(json, null));
        Assert.Equal("/media/movies/Movie.mkv", (string)json["Path"]!);
        Assert.Equal("https://cdn.example/Movie.mkv", (string)json["MediaSources"]![0]!["Path"]!);
    }

    [Fact]
    public void MixedListOnlyRedactsStrmItems()
    {
        var strmId = Guid.NewGuid();
        var localId = Guid.NewGuid();
        var items = new Dictionary<Guid, BaseItem>
        {
            [strmId] = CreateStrmItem(strmId),
            [localId] = new Video { Id = localId, Path = "/media/movies/Local.mkv" }
        };
        var redactor = new StrmPathJsonRedactor(id => items.TryGetValue(id, out var item) ? item : null);
        var json = new JsonObject
        {
            ["Items"] = new JsonArray(
                new JsonObject
                {
                    ["Id"] = strmId.ToString(),
                    ["Path"] = "https://host/stream/movie.mkv?token=secret"
                },
                new JsonObject
                {
                    ["Id"] = localId.ToString(),
                    ["Path"] = "/media/movies/Local.mkv"
                })
        };

        Assert.True(redactor.Redact(json, null));
        Assert.Equal("movie.mkv", (string)json["Items"]![0]!["Path"]!);
        Assert.Equal("/media/movies/Local.mkv", (string)json["Items"]![1]!["Path"]!);
    }

    [Fact]
    public void PlaybackInfoWithoutSourceIdInheritsRouteStrmItem()
    {
        var itemId = Guid.NewGuid();
        var item = CreateStrmItem(itemId);
        var redactor = new StrmPathJsonRedactor(id => id == itemId ? item : null);
        var json = new JsonObject
        {
            ["MediaSources"] = new JsonArray(new JsonObject
            {
                ["Path"] = SourceUrl
            })
        };

        Assert.True(redactor.Redact(json, itemId));
        Assert.Equal("episode.mkv", (string)json["MediaSources"]![0]!["Path"]!);
    }

    [Fact]
    public void PlaybackInfoDoesNotRedactAlternateNonStrmSource()
    {
        var routeId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var items = new Dictionary<Guid, BaseItem>
        {
            [routeId] = CreateStrmItem(routeId),
            [sourceId] = new Video { Id = sourceId, Path = "/media/movies/Alternate.mkv" }
        };
        var redactor = new StrmPathJsonRedactor(id => items.TryGetValue(id, out var item) ? item : null);
        var json = new JsonObject
        {
            ["MediaSources"] = new JsonArray(new JsonObject
            {
                ["Id"] = sourceId.ToString(),
                ["Path"] = "https://cdn.example/Alternate.mkv"
            })
        };

        Assert.False(redactor.Redact(json, routeId));
        Assert.Equal(
            "https://cdn.example/Alternate.mkv",
            (string)json["MediaSources"]![0]!["Path"]!);
    }

    [Fact]
    public void ExternalSubtitleStreamPathsAreRedactedForStrmItem()
    {
        var itemId = Guid.NewGuid();
        var item = CreateStrmItem(itemId);
        var redactor = new StrmPathJsonRedactor(id => id == itemId ? item : null);
        var json = new JsonObject
        {
            ["Id"] = itemId.ToString(),
            ["MediaStreams"] = new JsonArray(new JsonObject
            {
                ["Path"] = "https://host/subtitles/episode.srt?token=secret"
            })
        };

        Assert.True(redactor.Redact(json, null));
        Assert.Equal("episode.srt", (string)json["MediaStreams"]![0]!["Path"]!);
    }

    private static Video CreateStrmItem(Guid id)
        => new() { Id = id, Path = "/library/Show/Season 1/episode.strm" };
}
