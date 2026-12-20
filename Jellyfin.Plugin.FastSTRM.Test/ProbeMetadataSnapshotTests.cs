using System;
using System.Collections.Generic;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

namespace FastSTRM.Test;

public class ProbeMetadataSnapshotTests
{
    private static Episode CreateItem() => new()
    {
        Name = "疾风劲草",
        ForcedSortName = "疾风劲草",
        OriginalTitle = "疾风劲草",
        Overview = "国安反谍剧",
        OfficialRating = "PG-13",
        CustomRating = "custom",
        Tagline = "tagline",
        HomePageUrl = "https://example.invalid/show",
        OriginalLanguage = "zh",
        Genres = new[] { "悬疑", "剧情" },
        Studios = new[] { "CCTV-8" },
        Tags = new[] { "国产剧" },
        ProductionLocations = new[] { "CN" },
        ProductionYear = 2026,
        PremiereDate = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        IndexNumber = 1,
        ParentIndexNumber = 1,
        CommunityRating = 8.1f,
        CriticRating = 7.2f,
        PreferredMetadataCountryCode = "CN",
        PreferredMetadataLanguage = "zh-CN",
        SubtitleFiles = new[] { "/media/疾风劲草.S01E01.zh.ass" },
        AudioFiles = new[] { "/media/疾风劲草.S01E01.zh.mka" },
        ProviderIds = new Dictionary<string, string> { { "Tmdb", "300451" } }
    };

    [Fact]
    public void Restore_PutsBackEveryMetadataFieldTheEmbeddedProbeOverwrites()
    {
        var item = CreateItem();
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        // What FFProbeVideoInfo.FetchEmbeddedInfo does after EnableRemoteContentProbe=true.
        item.Name = "Clandestine Mission";
        item.ForcedSortName = "Clandestine Mission";
        item.OriginalTitle = "Clandestine Mission";
        item.Overview = "embedded overview";
        item.OfficialRating = "R";
        item.CustomRating = "embedded";
        item.Tagline = "embedded tagline";
        item.HomePageUrl = "https://example.invalid/embedded";
        item.OriginalLanguage = "en";
        item.Genres = new[] { "Action" };
        item.Studios = new[] { "Studio" };
        item.Tags = new[] { "tag" };
        item.ProductionLocations = new[] { "US" };
        item.ProductionYear = 2025;
        item.PremiereDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        item.EndDate = null;
        item.IndexNumber = 7;
        item.ParentIndexNumber = 2;
        item.CommunityRating = 1.0f;
        item.CriticRating = 1.0f;
        item.PreferredMetadataCountryCode = "US";
        item.PreferredMetadataLanguage = "en-US";
        item.SubtitleFiles = new[] { "/other.srt" };
        item.AudioFiles = new[] { "/other.mka" };
        item.ProviderIds = new Dictionary<string, string> { { "Tmdb", "999" } };

        Assert.True(snapshot.Restore(item));

        Assert.Equal("疾风劲草", item.Name);
        Assert.Equal("疾风劲草", item.ForcedSortName);
        Assert.Equal("疾风劲草", item.OriginalTitle);
        Assert.Equal("国安反谍剧", item.Overview);
        Assert.Equal("PG-13", item.OfficialRating);
        Assert.Equal("custom", item.CustomRating);
        Assert.Equal("tagline", item.Tagline);
        Assert.Equal("https://example.invalid/show", item.HomePageUrl);
        Assert.Equal("zh", item.OriginalLanguage);
        Assert.Equal(new[] { "悬疑", "剧情" }, item.Genres);
        Assert.Equal(new[] { "CCTV-8" }, item.Studios);
        Assert.Equal(new[] { "国产剧" }, item.Tags);
        Assert.Equal(new[] { "CN" }, item.ProductionLocations);
        Assert.Equal(2026, item.ProductionYear);
        Assert.Equal(new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc), item.PremiereDate);
        Assert.NotNull(item.EndDate);
        Assert.Equal(1, item.IndexNumber);
        Assert.Equal(1, item.ParentIndexNumber);
        Assert.Equal(8.1f, item.CommunityRating);
        Assert.Equal(7.2f, item.CriticRating);
        Assert.Equal("CN", item.PreferredMetadataCountryCode);
        Assert.Equal("zh-CN", item.PreferredMetadataLanguage);
        Assert.Equal(new[] { "/media/疾风劲草.S01E01.zh.ass" }, item.SubtitleFiles);
        Assert.Equal(new[] { "/media/疾风劲草.S01E01.zh.mka" }, item.AudioFiles);
        Assert.Equal("300451", item.ProviderIds["Tmdb"]);
    }

    [Fact]
    public void Restore_ReturnsFalseWhenTheProbeChangedNothing()
    {
        var item = CreateItem();
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        Assert.False(snapshot.Restore(item));
    }

    [Fact]
    public void Restore_LeavesStreamInfoAlone()
    {
        var item = CreateItem();
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        item.RunTimeTicks = TimeSpan.FromMinutes(45).Ticks;
        item.TotalBitrate = 12_000_000;
        item.Container = "mkv";
        item.Height = 2160;
        item.Width = 3840;

        Assert.False(snapshot.Restore(item));

        Assert.Equal(TimeSpan.FromMinutes(45).Ticks, item.RunTimeTicks);
        Assert.Equal(12_000_000, item.TotalBitrate);
        Assert.Equal("mkv", item.Container);
        Assert.Equal(2160, item.Height);
        Assert.Equal(3840, item.Width);
    }

    [Fact]
    public void Restore_TreatsReorderedEqualArraysAsUnchanged()
    {
        var item = CreateItem();
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        item.Genres = new[] { "悬疑", "剧情" };

        Assert.False(snapshot.Restore(item));
    }

    [Fact]
    public void Restore_KeepsMetadataScrapedDuringTheFirstProbe()
    {
        // A brand-new item raises ItemAdded before its first metadata refresh runs, so the
        // snapshot is taken while every metadata field is still empty.
        var item = new Episode { Path = "/media/新剧.S01E01.strm" };
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        // The first refresh (or the probe's own FullRefresh) fills in metadata while probing.
        item.Name = "新剧";
        item.Overview = "刮削简介";
        item.Genres = new[] { "悬疑", "剧情" };
        item.ProductionYear = 2026;
        item.PremiereDate = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        item.OfficialRating = "PG-13";
        item.ProviderIds = new Dictionary<string, string> { { "Tmdb", "300451" } };

        Assert.False(snapshot.Restore(item));

        Assert.Equal("新剧", item.Name);
        Assert.Equal("刮削简介", item.Overview);
        Assert.Equal(new[] { "悬疑", "剧情" }, item.Genres);
        Assert.Equal(2026, item.ProductionYear);
        Assert.Equal(new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc), item.PremiereDate);
        Assert.Equal("PG-13", item.OfficialRating);
        Assert.Equal("300451", item.ProviderIds["Tmdb"]);
    }

    [Fact]
    public void Restore_MergesProviderIdsInsteadOfReplacingNewOnes()
    {
        var item = CreateItem();
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        // The scrape replaced the dictionary with one carrying a new provider ID.
        item.ProviderIds = new Dictionary<string, string> { { "Tvdb", "12345" } };

        Assert.True(snapshot.Restore(item));

        Assert.Equal("300451", item.ProviderIds["Tmdb"]);
        Assert.Equal("12345", item.ProviderIds["Tvdb"]);
    }

    [Fact]
    public void Restore_KeepsNewProviderIdsAddedDuringTheProbe()
    {
        var item = CreateItem();
        var snapshot = ProbeMetadataSnapshot.Capture(item);

        item.ProviderIds = new Dictionary<string, string>
        {
            { "Tmdb", "300451" },
            { "Tvdb", "12345" }
        };

        Assert.False(snapshot.Restore(item));

        Assert.Equal("300451", item.ProviderIds["Tmdb"]);
        Assert.Equal("12345", item.ProviderIds["Tvdb"]);
    }
}
