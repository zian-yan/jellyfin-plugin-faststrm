using System;
using System.Linq;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

namespace FastSTRM.Test;

public class SeriesProbeTests
{
    private static Episode Episode(string path, long? runtimeTicks = null)
        => new() { Path = path, RunTimeTicks = runtimeTicks };

    [Fact]
    public void SelectCandidates_OnlySelectsUnprobedStrmItems()
    {
        var unprobed = Episode("/media/show/episode-01.strm");
        var probed = Episode("/media/show/episode-02.strm", runtimeTicks: 1_200_000_000);
        var other = Episode("/media/show/episode-03.mkv");
        var otherUnprobed = Episode("/media/show/episode-04.mp4");

        var candidates = SeriesProbeSelection.SelectCandidates(new BaseItem[]
        {
            unprobed,
            probed,
            other,
            otherUnprobed
        });

        Assert.Single(candidates);
        Assert.Same(unprobed, candidates[0]);
    }

    [Theory]
    [InlineData("/media/show/episode.strm", null, true)]
    [InlineData("/media/show/episode.strm", 0L, true)]
    [InlineData("/media/show/episode.strm", 10L, false)]
    [InlineData("/media/show/episode.mkv", null, false)]
    [InlineData(null, null, false)]
    public void IsCandidate_FollowsStreamInfoAndStrmRules(string? path, long? runtimeTicks, bool expected)
    {
        var item = path is null ? null : new Episode { Path = path, RunTimeTicks = runtimeTicks };

        Assert.Equal(expected, SeriesProbeSelection.IsCandidate(item));
    }

    [Fact]
    public void SelectCandidates_AcceptsUnprobedStrmMovie()
    {
        var unprobed = new Movie { Path = "/media/movies/movie.strm" };
        var probed = new Movie { Path = "/media/movies/probed.strm", RunTimeTicks = 1_200_000_000 };
        var other = new Movie { Path = "/media/movies/movie.mkv" };

        var candidates = SeriesProbeSelection.SelectCandidates(new BaseItem[]
        {
            unprobed,
            probed,
            other
        });

        Assert.Single(candidates);
        Assert.Same(unprobed, candidates[0]);
    }

    [Fact]
    public void IsProbeTarget_AcceptsSeriesAndMoviesOnly()
    {
        Assert.True(SeriesProbeSelection.IsProbeTarget(new Series()));
        Assert.True(SeriesProbeSelection.IsProbeTarget(new Movie()));
        Assert.False(SeriesProbeSelection.IsProbeTarget(new Episode()));
        Assert.False(SeriesProbeSelection.IsProbeTarget(null));
    }

    [Fact]
    public void StatusRecord_KeepsSeriesShapeAndCarriesItemKind()
    {
        var id = Guid.NewGuid();
        var movieStatus = new SeriesProbeStatus(
            id, "Movie", "Idle", false, 1, 0, 1, 0, 0, 0, 0, string.Empty, "Movie");
        var legacyStatus = new SeriesProbeStatus(
            id, "Series", "Idle", false, 0, 0, 0, 0, 0, 0, 0, string.Empty);

        Assert.Equal(id, movieStatus.SeriesId);
        Assert.Equal(id, movieStatus.ItemId);
        Assert.Equal("Movie", movieStatus.ItemName);
        Assert.Equal("Movie", movieStatus.ItemKind);
        Assert.Equal("Series", legacyStatus.ItemKind);
    }

    [Fact]
    public void SeriesProbeControllerActions_AreAdminOnly()
    {
        var controller = typeof(FastSTRM.Api.FastStrmController);
        var attributes = controller.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .ToArray();

        Assert.Contains(attributes, attribute => attribute.Policy == "RequiresElevation");
        Assert.Contains(
            controller.GetMethods().Select(method => method.Name),
            name => name == nameof(FastSTRM.Api.FastStrmController.GetSeriesProbeStatus));
        Assert.Contains(
            controller.GetMethods().Select(method => method.Name),
            name => name == nameof(FastSTRM.Api.FastStrmController.StartSeriesProbe));
    }
}
