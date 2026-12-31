using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.IntroOutro;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaSegments;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public class IntroOutroCoordinatorTests
{
    [Fact]
    public async Task Fetch_QueriesBothSourcesAndFillsMissingTypesFromTheOtherDb()
    {
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => Complete(
                Range(MediaSegmentType.Intro, 10, 30),
                Range(MediaSegmentType.Recap, 1, 5),
                Range(MediaSegmentType.Outro, 900, 990),
                Range(MediaSegmentType.Preview, 995, 1000)));
        var otherDb = new StubSource(
            IntroOutroDataSource.TheOtherDb,
            _ => Complete(
                Range(MediaSegmentType.Intro, 100, 120),
                Range(MediaSegmentType.Commercial, 400, 420)));
        var coordinator = CreateCoordinator(introDb, otherDb);

        var result = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            Settings(useIntroDb: true, useOtherDb: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, result.Outcome);
        Assert.Equal(1, introDb.Calls);
        Assert.Equal(1, otherDb.Calls);
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Intro && segment.StartTicks == Seconds(10));
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Commercial);
        Assert.DoesNotContain(result.Segments, segment => segment.StartTicks == Seconds(100));
    }

    [Fact]
    public async Task Fetch_UsesOnlySelectedSource()
    {
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => throw new InvalidOperationException("TheIntroDB must not be called"));
        var otherDb = new StubSource(
            IntroOutroDataSource.TheOtherDb,
            _ => Complete(Range(MediaSegmentType.Intro, 10, 30)));
        var coordinator = CreateCoordinator(introDb, otherDb);

        var result = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheOtherDb,
            Settings(useIntroDb: true, useOtherDb: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, result.Outcome);
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Intro);
        Assert.Equal(0, introDb.Calls);
        Assert.Equal(1, otherDb.Calls);
    }

    [Fact]
    public async Task CleanupService_DisposesLinkedCtsAfterRunCompletes()
    {
        var libraryId = Guid.NewGuid();
        using var appStoppingCts = new CancellationTokenSource();

        var libraryManager = DispatchProxy.Create<ILibraryManager, CleanupStubProxy>();
        ((CleanupStubProxy)(object)libraryManager).Handler = (method, _) =>
        {
            if (method.Name == nameof(ILibraryManager.GetVirtualFolders))
            {
                return new List<VirtualFolderInfo> { new() { ItemId = libraryId.ToString("N"), Name = "Movies" } };
            }

            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return new List<BaseItem>();
            }

            return null;
        };

        var segmentManager = DispatchProxy.Create<IMediaSegmentManager, CleanupStubProxy>();
        var lifetime = DispatchProxy.Create<IHostApplicationLifetime, CleanupStubProxy>();
        ((CleanupStubProxy)(object)lifetime).Handler = (method, _) =>
            method.Name == "get_" + nameof(IHostApplicationLifetime.ApplicationStopping)
                ? appStoppingCts.Token
                : CancellationToken.None;

        var service = new IntroOutroCleanupService(
            libraryManager,
            segmentManager,
            new IntroOutroClearContext(),
            new IntroOutroOperationGate(),
            lifetime,
            NullLogger<IntroOutroCleanupService>.Instance);

        Assert.Equal(IntroOutroCleanupStartResult.Started, service.Start(libraryId));

        var runTaskField = typeof(IntroOutroCleanupService).GetField("_runTask", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var runCtsField = typeof(IntroOutroCleanupService).GetField("_runCts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var runTask = (Task?)runTaskField.GetValue(service);
        Assert.NotNull(runTask);
        await runTask!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(runCtsField.GetValue(service));
        Assert.Equal(IntroOutroCleanupState.Completed, service.GetSnapshot().State);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Fetch_PreservesExistingWhenAnySelectedSourceIsInconclusive()
    {
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => Complete(Range(MediaSegmentType.Intro, 10, 30)));
        var otherDb = new StubSource(
            IntroOutroDataSource.TheOtherDb,
            _ => IntroOutroSourceResult.Inconclusive("HTTP 503"));
        var coordinator = CreateCoordinator(introDb, otherDb);

        var result = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            Settings(useIntroDb: true, useOtherDb: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Preserve, result.Outcome);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task Fetch_AppliesEmptyWhenAllSelectedSourcesCompleteWithNoData()
    {
        var introDb = new StubSource(IntroOutroDataSource.TheIntroDb, _ => Complete());
        var otherDb = new StubSource(IntroOutroDataSource.TheOtherDb, _ => Complete());
        var coordinator = CreateCoordinator(introDb, otherDb);

        var result = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            Settings(useIntroDb: true, useOtherDb: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, result.Outcome);
        Assert.Empty(result.Segments);
        Assert.Equal(1, introDb.Calls);
        Assert.Equal(1, otherDb.Calls);
    }

    [Fact]
    public void Normalizer_ClampsMergesAndDropsInvalidSegments()
    {
        var normalized = IntroOutroSegmentNormalizer.ByType(
            [
                Range(MediaSegmentType.Intro, 0, 30),
                Range(MediaSegmentType.Intro, 20, 60),
                Range(MediaSegmentType.Outro, 900, null),
                Range(MediaSegmentType.Recap, 990, 1200),
                Range(MediaSegmentType.Preview, 1000, 1100),
                Range(MediaSegmentType.Commercial, 100, 50)
            ],
            Seconds(1000));

        var intro = Assert.Single(normalized[MediaSegmentType.Intro]);
        Assert.Equal(0, intro.StartTicks);
        Assert.Equal(Seconds(60), intro.EndTicks);
        var outro = Assert.Single(normalized[MediaSegmentType.Outro]);
        Assert.Equal(Seconds(900), outro.StartTicks);
        Assert.Equal(Seconds(1000), outro.EndTicks);
        var recap = Assert.Single(normalized[MediaSegmentType.Recap]);
        Assert.Equal(Seconds(1000), recap.EndTicks);
        Assert.False(normalized.ContainsKey(MediaSegmentType.Preview));
        Assert.False(normalized.ContainsKey(MediaSegmentType.Commercial));
    }

    [Fact]
    public void Settings_NormalizeDuplicateLibrariesAndKeys()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var tooLong = new string('x', IntroOutroSettings.MaxApiKeyLength + 10);
        var settings = IntroOutroSettings.From(new PluginConfiguration
        {
            EnableIntroOutroFetch = true,
            IntroOutroTheIntroDbApiKey = "  intro-key  ",
            IntroOutroTheOtherDbApiKey = " " + tooLong + " ",
            IntroOutroLibraries =
            [
                new IntroOutroLibraryConfiguration { LibraryId = first, UseTheIntroDb = true },
                new IntroOutroLibraryConfiguration { LibraryId = first, UseTheOtherDb = true },
                new IntroOutroLibraryConfiguration { LibraryId = first, UseIntroDb = true },
                new IntroOutroLibraryConfiguration { LibraryId = second, UseTheIntroDb = true, UseTheOtherDb = true, UseIntroDb = true },
                new IntroOutroLibraryConfiguration { LibraryId = Guid.NewGuid() }
            ]
        });

        Assert.True(settings.Enabled);
        Assert.Equal(2, settings.Libraries.Count);
        Assert.Equal(
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb | IntroOutroSources.IntroDb,
            settings.Libraries[first]);
        Assert.Equal("intro-key", settings.TheIntroDbApiKey);
        Assert.Equal(IntroOutroSettings.MaxApiKeyLength, settings.TheOtherDbApiKey.Length);
        Assert.True(settings.SkipExistingSegments);
        Assert.False(settings.AllowMissingRuntime);
    }

    [Fact]
    public async Task Fetch_FillsMissingTypesFromIntroDbAndTracksItsQuota()
    {
        var quota = new IntroOutroSourceQuota();
        var theIntroDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => Complete(Range(MediaSegmentType.Intro, 10, 30)));
        var theOtherDb = new StubSource(
            IntroOutroDataSource.TheOtherDb,
            _ => Complete(Range(MediaSegmentType.Commercial, 400, 420)));
        var introDb = new StubSource(
            IntroOutroDataSource.IntroDb,
            _ => Complete(
                Range(MediaSegmentType.Intro, 15, 35),
                Range(MediaSegmentType.Outro, 900, 990)));
        var coordinator = new IntroOutroFetchCoordinator(
            [theIntroDb, theOtherDb, introDb],
            quota,
            NullLogger<IntroOutroFetchCoordinator>.Instance);

        var result = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb | IntroOutroSources.IntroDb,
            Settings(useIntroDb: true, useOtherDb: true, useIntroDbApp: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, result.Outcome);
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Intro && segment.StartTicks == Seconds(10));
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Commercial);
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Outro && segment.StartTicks == Seconds(900));

        var now = DateTimeOffset.UtcNow;
        Assert.True(quota.MarkReached(IntroOutroDataSource.IntroDb, now.AddMinutes(30), now));
        Assert.Equal(IntroOutroSources.IntroDb, quota.GetReachedSources(now));
    }

    [Fact]
    public void SkipExistingSegments_CanBeDisabled()
    {
        var settings = Settings(useIntroDb: true, useOtherDb: false, skipExistingSegments: false);

        Assert.False(settings.SkipExistingSegments);
    }

    [Fact]
    public void Provider_SkipsLookupWhenOwnIntroOrOutroSegmentExists()
    {
        var enabled = Settings(useIntroDb: true, useOtherDb: true);

        Assert.False(IntroOutroSegmentProvider.ShouldSkipLookup(enabled, []));
        Assert.False(IntroOutroSegmentProvider.ShouldSkipLookup(
            enabled,
            [new MediaSegmentDto { Type = MediaSegmentType.Recap }]));
        Assert.False(IntroOutroSegmentProvider.ShouldSkipLookup(
            enabled,
            [new MediaSegmentDto { Type = MediaSegmentType.Preview }]));
        Assert.False(IntroOutroSegmentProvider.ShouldSkipLookup(
            enabled,
            [new MediaSegmentDto { Type = MediaSegmentType.Commercial }]));
        Assert.True(IntroOutroSegmentProvider.ShouldSkipLookup(
            enabled,
            [new MediaSegmentDto { Type = MediaSegmentType.Intro }]));
        Assert.True(IntroOutroSegmentProvider.ShouldSkipLookup(
            enabled,
            [new MediaSegmentDto { Type = MediaSegmentType.Outro }]));

        var disabled = Settings(useIntroDb: true, useOtherDb: true, skipExistingSegments: false);
        Assert.False(IntroOutroSegmentProvider.ShouldSkipLookup(
            disabled,
            [new MediaSegmentDto { Type = MediaSegmentType.Intro }]));
    }

    [Fact]
    public void FetchTask_HasNoDefaultTriggerAndUsesStableCategoryAndKey()
    {
        var task = new IntroOutroFetchTask(
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            NullLogger<IntroOutroFetchTask>.Instance);

        Assert.Empty(task.GetDefaultTriggers());
        Assert.Equal("FastSTRM", task.Category);
        Assert.Equal("FastSTRM.IntroOutro.Fetch", task.Key);
    }

    [Fact]
    public void FetchTask_IsAPublicExportedTypeForJellyfinTaskDiscovery()
    {
        var type = typeof(IntroOutroFetchTask);

        Assert.True(type.IsPublic);
        Assert.True(typeof(IScheduledTask).IsAssignableFrom(type));
        Assert.Contains(
            type.GetConstructors(),
            constructor => constructor.IsPublic
                && constructor.GetParameters().Length == 1
                && constructor.GetParameters()[0].ParameterType == typeof(IServiceProvider));
    }

    [Fact]
    public async Task Fetch_SkipsSourcesAndStopsAfterDailyLimitUntilReset()
    {
        var quota = new IntroOutroSourceQuota();
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => IntroOutroSourceResult.DailyLimitReached(DateTimeOffset.UtcNow.AddHours(1)));
        var otherDb = new StubSource(
            IntroOutroDataSource.TheOtherDb,
            _ => Complete(Range(MediaSegmentType.Intro, 1, 5)));
        var coordinator = new IntroOutroFetchCoordinator(
            [introDb, otherDb],
            quota,
            NullLogger<IntroOutroFetchCoordinator>.Instance);
        var both = Settings(useIntroDb: true, useOtherDb: true);

        var first = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            both,
            CancellationToken.None);
        var second = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            both,
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Preserve, first.Outcome);
        Assert.Equal(IntroOutroFetchOutcome.Preserve, second.Outcome);
        Assert.Equal(1, introDb.Calls);
        Assert.Equal(0, otherDb.Calls);
        Assert.True(quota.IsReached(IntroOutroDataSource.TheIntroDb));

        var otherOnly = await coordinator.FetchAsync(
            Request(),
            IntroOutroSources.TheOtherDb,
            both,
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, otherOnly.Outcome);
        Assert.Equal(1, otherDb.Calls);
    }

    [Fact]
    public void Task_HasProcessableLibraryOnlyWhenNoRequiredSourceIsExhausted()
    {
        var quota = new IntroOutroSourceQuota();
        var now = DateTimeOffset.UtcNow;
        Assert.True(quota.MarkReached(
            IntroOutroDataSource.TheIntroDb,
            now.AddMinutes(30),
            now));

        Assert.False(IntroOutroFetchTask.HasProcessableLibrary(
            Settings(useIntroDb: true, useOtherDb: true),
            quota,
            now));
        Assert.True(IntroOutroFetchTask.HasProcessableLibrary(
            Settings(useIntroDb: false, useOtherDb: true),
            quota,
            now));
        Assert.True(IntroOutroFetchTask.HasProcessableLibrary(
            Settings(useIntroDb: true, useOtherDb: true),
            quota,
            now.AddHours(1)));
    }

    [Fact]
    public async Task FetchWithoutRuntime_KeepsOnlyExplicitSegmentsAndMarksResultPartial()
    {
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => Complete(
                Range(MediaSegmentType.Intro, 1, 5),
                Range(MediaSegmentType.Intro, 3, 8),
                Range(MediaSegmentType.Outro, 900, null)));
        var otherDb = new StubSource(
            IntroOutroDataSource.TheOtherDb,
            _ => IntroOutroSourceResult.AmbiguousVersion("multiple versions"));
        var coordinator = CreateCoordinator(introDb, otherDb);

        var result = await coordinator.FetchAsync(
            Request() with { RuntimeTicks = 0 },
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            Settings(useIntroDb: true, useOtherDb: true, allowMissingRuntime: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, result.Outcome);
        Assert.True(result.IsPartial);
        var intro = Assert.Single(result.Segments);
        Assert.Equal(MediaSegmentType.Intro, intro.Type);
        Assert.Equal(Seconds(1), intro.StartTicks);
        Assert.Equal(Seconds(8), intro.EndTicks);
        Assert.Equal(1, otherDb.Calls);
    }

    [Fact]
    public async Task FetchWithoutRuntime_DoesNothingWhenFallbackIsDisabled()
    {
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => Complete(Range(MediaSegmentType.Intro, 1, 5)));
        var coordinator = CreateCoordinator(introDb);

        var result = await coordinator.FetchAsync(
            Request() with { RuntimeTicks = 0 },
            IntroOutroSources.TheIntroDb,
            Settings(useIntroDb: true, useOtherDb: false),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Preserve, result.Outcome);
        Assert.Equal(0, introDb.Calls);
    }

    [Fact]
    public async Task FetchWithoutRuntime_CompleteExplicitResultIsNotPartial()
    {
        var introDb = new StubSource(
            IntroOutroDataSource.TheIntroDb,
            _ => Complete(Range(MediaSegmentType.Intro, 1, 5)));
        var coordinator = CreateCoordinator(introDb);

        var result = await coordinator.FetchAsync(
            Request() with { RuntimeTicks = 0 },
            IntroOutroSources.TheIntroDb,
            Settings(useIntroDb: true, useOtherDb: false, allowMissingRuntime: true),
            CancellationToken.None);

        Assert.Equal(IntroOutroFetchOutcome.Apply, result.Outcome);
        Assert.False(result.IsPartial);
        Assert.Single(result.Segments, segment => segment.Type == MediaSegmentType.Intro);
    }

    [Fact]
    public void NormalizerWithoutRuntime_KeepsExplicitRangesAndDropsOpenEndedRanges()
    {
        var normalized = IntroOutroSegmentNormalizer.ByTypeWithoutRuntime(
        [
            Range(MediaSegmentType.Intro, 1, 5),
            Range(MediaSegmentType.Intro, 3, 8),
            Range(MediaSegmentType.Outro, 900, null)
        ]);

        var intro = Assert.Single(normalized[MediaSegmentType.Intro]);
        Assert.Equal(Seconds(1), intro.StartTicks);
        Assert.Equal(Seconds(8), intro.EndTicks);
        Assert.False(normalized.ContainsKey(MediaSegmentType.Outro));
    }

    [Fact]
    public void Provider_PreservesExistingSegmentsForPartialFallbackResult()
    {
        var partial = IntroOutroFetchResult.Apply(
            [new IntroOutroSegment(MediaSegmentType.Intro, 1, 2)],
            isPartial: true);
        var existing = new MediaSegmentDto[] { new() { Type = MediaSegmentType.Outro } };

        Assert.True(IntroOutroSegmentProvider.ShouldPreserveExistingForPartial(partial, existing));
        Assert.False(IntroOutroSegmentProvider.ShouldPreserveExistingForPartial(partial, []));
        Assert.False(IntroOutroSegmentProvider.ShouldPreserveExistingForPartial(
            IntroOutroFetchResult.Apply([new IntroOutroSegment(MediaSegmentType.Intro, 1, 2)]),
            existing));
    }

    [Fact]
    public async Task ClearContext_FlowsAcrossAwaitAndIsRestored()
    {
        var context = new IntroOutroClearContext();
        Assert.Null(context.Current);

        using (var lease = context.Begin())
        {
            await RunAsync();
            Assert.NotNull(context.Current);
            context.Current!.RecordExisting(
            [
                new MediaSegmentDto { Type = MediaSegmentType.Intro, StartTicks = 1, EndTicks = 2 }
            ]);
            Assert.Equal(1, lease.Scope.ItemsWithSegments);
            Assert.Equal(1, lease.Scope.Segments);
        }

        Assert.Null(context.Current);

        async Task RunAsync()
        {
            await Task.Yield();
            Assert.NotNull(context.Current);
        }
    }

    [Fact]
    public void ItemLabel_FormatsEpisodesAndMoviesWithoutFilePaths()
    {
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            ParentIndexNumber = 1,
            IndexNumber = 5,
            Name = "大学",
            Path = "/data/aria2/strm/日韩美剧/黑道家族 (1999) {tmdb-1398}/Season 01/黑道家族.S01E05.strm"
        };
        Assert.Equal("黑道家族 S1E5", IntroOutroItemLabel.Format(episode));

        var multiEpisode = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            ParentIndexNumber = 1,
            IndexNumber = 5,
            IndexNumberEnd = 6,
            Path = "/data/aria2/strm/show/s01e05-e06.strm"
        };
        Assert.Equal("黑道家族 S1E5-E6", IntroOutroItemLabel.Format(multiEpisode));

        var special = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            ParentIndexNumber = 0,
            IndexNumber = 1,
            Path = "/data/aria2/strm/show/s00e01.strm"
        };
        Assert.Equal("黑道家族 S0E1", IntroOutroItemLabel.Format(special));

        var noSeason = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            IndexNumber = 5,
            Path = "/data/aria2/strm/show/e05.strm"
        };
        Assert.Equal("黑道家族 E5", IntroOutroItemLabel.Format(noSeason));

        var noNumbers = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            Name = "特别篇",
            Path = "/data/aria2/strm/show/special.strm"
        };
        Assert.Equal("黑道家族 - 特别篇", IntroOutroItemLabel.Format(noNumbers));

        var seriesId = Guid.NewGuid();
        var libraryManager = DispatchProxy.Create<ILibraryManager, CleanupStubProxy>();
        ((CleanupStubProxy)(object)libraryManager).Handler = (method, args) =>
            method.Name == nameof(ILibraryManager.GetItemById)
            && args?.Length == 1
            && args[0] is Guid id
            && id == seriesId
                ? new Series { Id = seriesId, Name = "黑道家族" }
                : null;

        var episodeWithLibrarySeries = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesId = seriesId,
            ParentIndexNumber = 1,
            IndexNumber = 5,
            Path = "/data/aria2/strm/show/s01e05.strm"
        };
        Assert.Equal("黑道家族 S1E5", IntroOutroItemLabel.Format(episodeWithLibrarySeries, libraryManager));

        var unnamedEpisode = new Episode
        {
            Id = Guid.NewGuid(),
            Path = "/data/secret/path/episode.strm"
        };
        var unnamedLabel = IntroOutroItemLabel.Format(unnamedEpisode);
        Assert.Equal(unnamedEpisode.Id.ToString("N"), unnamedLabel);
        Assert.DoesNotContain("/data/secret", unnamedLabel);

        var movie = new Movie
        {
            Id = Guid.NewGuid(),
            Name = "盗梦空间",
            ProductionYear = 2010,
            Path = "/data/aria2/strm/电影/盗梦空间.strm"
        };
        Assert.Equal("盗梦空间 (2010)", IntroOutroItemLabel.Format(movie));

        var movieWithYearInName = new Movie
        {
            Id = Guid.NewGuid(),
            Name = "盗梦空间 (2010)",
            ProductionYear = 2010,
            Path = "/data/aria2/strm/电影/盗梦空间.strm"
        };
        Assert.Equal("盗梦空间 (2010)", IntroOutroItemLabel.Format(movieWithYearInName));

        var movieWithoutYear = new Movie
        {
            Id = Guid.NewGuid(),
            Name = "盗梦空间",
            Path = "/data/aria2/strm/电影/盗梦空间.strm"
        };
        Assert.Equal("盗梦空间", IntroOutroItemLabel.Format(movieWithoutYear));

        var runEpisode = IntroOutroItemLabel.CreateSegmentRunItem(episode, "黑道家族 S1E5");
        Assert.IsType<Episode>(runEpisode);
        Assert.Equal(episode.Id, runEpisode.Id);
        Assert.Equal("黑道家族 S1E5", runEpisode.Path);
        Assert.Equal("黑道家族 S1E5", runEpisode.Name);

        var runMovie = IntroOutroItemLabel.CreateSegmentRunItem(movie, "盗梦空间 (2010)");
        Assert.IsType<Movie>(runMovie);
        Assert.Equal(movie.Id, runMovie.Id);
        Assert.Equal("盗梦空间 (2010)", runMovie.Path);
        Assert.Equal("盗梦空间 (2010)", runMovie.Name);
    }

    [Fact]
    public async Task FetchTask_PassesDisplayLabelItemToSegmentManagerAndResolvesRealItemInSupports()
    {
        var libraryId = Guid.NewGuid();
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            ParentIndexNumber = 1,
            IndexNumber = 5,
            Name = "大学",
            Path = "/data/aria2/strm/日韩美剧/黑道家族 (1999) {tmdb-1398}/Season 01/黑道家族.S01E05.strm",
            RunTimeTicks = Seconds(3000)
        };
        var folder = new Folder { Id = libraryId, Name = "日韩美剧" };
        var settings = IntroOutroSettings.From(new PluginConfiguration
        {
            EnableIntroOutroFetch = true,
            IntroOutroLibraries =
            [
                new IntroOutroLibraryConfiguration { LibraryId = libraryId, UseTheIntroDb = true }
            ]
        });
        var settingsProvider = new StaticSettingsProvider(settings);
        var fetchContext = new IntroOutroFetchContext();
        var clearContext = new IntroOutroClearContext();

        var libraryManager = DispatchProxy.Create<ILibraryManager, CleanupStubProxy>();
        ((CleanupStubProxy)(object)libraryManager).Handler = (method, args) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return new List<BaseItem> { episode };
            }

            if (method.Name == nameof(ILibraryManager.GetLibraryOptions))
            {
                return new LibraryOptions();
            }

            if (method.Name == nameof(ILibraryManager.GetCollectionFolders))
            {
                return ReferenceEquals(args?[0], episode)
                    ? new List<Folder> { folder }
                    : new List<Folder>();
            }

            return null;
        };

        var provider = new IntroOutroSegmentProvider(
            libraryManager,
            settingsProvider,
            CreateCoordinator(),
            clearContext,
            fetchContext,
            NullLogger<IntroOutroSegmentProvider>.Instance);

        BaseItem? passedToGetSupported = null;
        BaseItem? passedToRunProviders = null;
        LibraryOptions? passedLibraryOptions = null;
        bool? supportsResultDuringRun = null;

        var segmentManager = DispatchProxy.Create<IMediaSegmentManager, CleanupStubProxy>();
        ((CleanupStubProxy)(object)segmentManager).Handler = (method, args) =>
        {
            if (method.Name == nameof(IMediaSegmentManager.GetSupportedProviders))
            {
                passedToGetSupported = args?[0] as BaseItem;
                return new (string Name, string Id)[]
                {
                    (IntroOutroSegmentProvider.ProviderName, "faststrm"),
                    ("Chapter Segments", "chapters")
                };
            }

            if (method.Name == nameof(IMediaSegmentManager.RunSegmentPluginProviders))
            {
                passedToRunProviders = args?[0] as BaseItem;
                passedLibraryOptions = args?[1] as LibraryOptions;
                return RunAsync(passedToRunProviders!);
            }

            return null;

            async Task RunAsync(BaseItem runItem)
            {
                supportsResultDuringRun = await provider.Supports(runItem);
            }
        };

        var task = new IntroOutroFetchTask(
            libraryManager,
            segmentManager,
            settingsProvider,
            new IntroOutroOperationGate(),
            new IntroOutroSourceQuota(),
            fetchContext,
            NullLogger<IntroOutroFetchTask>.Instance);

        await task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        Assert.Same(episode, passedToGetSupported);
        Assert.NotNull(passedToRunProviders);
        Assert.NotSame(episode, passedToRunProviders);
        Assert.IsType<Episode>(passedToRunProviders);
        Assert.Equal(episode.Id, passedToRunProviders!.Id);
        Assert.Equal("黑道家族 S1E5", passedToRunProviders.Path);
        Assert.Equal("黑道家族 S1E5", passedToRunProviders.Name);
        Assert.Equal(episode.RunTimeTicks, passedToRunProviders.RunTimeTicks);
        Assert.NotNull(passedLibraryOptions);
        Assert.Contains("Chapter Segments", passedLibraryOptions!.DisabledMediaSegmentProviders);
        Assert.DoesNotContain(IntroOutroSegmentProvider.ProviderName, passedLibraryOptions.DisabledMediaSegmentProviders);
        Assert.True(supportsResultDuringRun);
        Assert.Null(fetchContext.Current);
        Assert.Contains(".strm", episode.Path);
    }

    [Fact]
    public async Task CleanupService_PassesDisplayLabelItemToSegmentManager()
    {
        var libraryId = Guid.NewGuid();
        using var appStoppingCts = new CancellationTokenSource();
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            SeriesName = "黑道家族",
            ParentIndexNumber = 1,
            IndexNumber = 5,
            Path = "/data/aria2/strm/日韩美剧/黑道家族 (1999) {tmdb-1398}/Season 01/黑道家族.S01E05.strm"
        };

        var libraryManager = DispatchProxy.Create<ILibraryManager, CleanupStubProxy>();
        ((CleanupStubProxy)(object)libraryManager).Handler = (method, _) =>
        {
            if (method.Name == nameof(ILibraryManager.GetVirtualFolders))
            {
                return new List<VirtualFolderInfo> { new() { ItemId = libraryId.ToString("N"), Name = "日韩美剧" } };
            }

            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return new List<BaseItem> { episode };
            }

            return null;
        };

        BaseItem? passedToRunProviders = null;
        var segmentManager = DispatchProxy.Create<IMediaSegmentManager, CleanupStubProxy>();
        ((CleanupStubProxy)(object)segmentManager).Handler = (method, args) =>
        {
            if (method.Name == nameof(IMediaSegmentManager.GetSupportedProviders))
            {
                return Array.Empty<(string Name, string Id)>();
            }

            if (method.Name == nameof(IMediaSegmentManager.RunSegmentPluginProviders))
            {
                passedToRunProviders = args?[0] as BaseItem;
                return Task.CompletedTask;
            }

            return null;
        };

        var lifetime = DispatchProxy.Create<IHostApplicationLifetime, CleanupStubProxy>();
        ((CleanupStubProxy)(object)lifetime).Handler = (method, _) =>
            method.Name == "get_" + nameof(IHostApplicationLifetime.ApplicationStopping)
                ? appStoppingCts.Token
                : CancellationToken.None;

        var service = new IntroOutroCleanupService(
            libraryManager,
            segmentManager,
            new IntroOutroClearContext(),
            new IntroOutroOperationGate(),
            lifetime,
            NullLogger<IntroOutroCleanupService>.Instance);

        Assert.Equal(IntroOutroCleanupStartResult.Started, service.Start(libraryId));
        var runTaskField = typeof(IntroOutroCleanupService).GetField("_runTask", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var runTask = (Task?)runTaskField.GetValue(service);
        Assert.NotNull(runTask);
        await runTask!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(passedToRunProviders);
        Assert.Equal(episode.Id, passedToRunProviders!.Id);
        Assert.Equal("黑道家族 S1E5", passedToRunProviders.Path);
        Assert.Equal("黑道家族 S1E5", passedToRunProviders.Name);
    }

    private static IntroOutroFetchCoordinator CreateCoordinator(params IIntroOutroSource[] sources)
        => new(
            sources,
            new IntroOutroSourceQuota(),
            NullLogger<IntroOutroFetchCoordinator>.Instance);

    private static IntroOutroSettings Settings(
        bool useIntroDb,
        bool useOtherDb,
        bool skipExistingSegments = true,
        bool allowMissingRuntime = false,
        bool useIntroDbApp = false)
        => IntroOutroSettings.From(new PluginConfiguration
        {
            EnableIntroOutroFetch = true,
            IntroOutroSkipExistingSegments = skipExistingSegments,
            IntroOutroAllowMissingRuntime = allowMissingRuntime,
            IntroOutroLibraries =
            [
                new IntroOutroLibraryConfiguration
                {
                    LibraryId = Guid.NewGuid(),
                    UseTheIntroDb = useIntroDb,
                    UseTheOtherDb = useOtherDb,
                    UseIntroDb = useIntroDbApp
                }
            ]
        });

    private static IntroOutroLookupRequest Request()
        => new()
        {
            ItemId = Guid.NewGuid(),
            Kind = IntroOutroMediaKind.Movie,
            TmdbId = "123",
            RuntimeTicks = Seconds(1000)
        };

    private static IntroOutroRange Range(MediaSegmentType type, long? startSeconds, long? endSeconds)
        => new(
            type,
            startSeconds is null ? null : Seconds(startSeconds.Value),
            endSeconds is null ? null : Seconds(endSeconds.Value));

    private static IntroOutroSourceResult Complete(params IntroOutroRange[] ranges)
        => IntroOutroSourceResult.Complete(ranges);

    private static long Seconds(long seconds) => TimeSpan.FromSeconds(seconds).Ticks;

    private sealed class StubSource : IIntroOutroSource
    {
        private readonly Func<IntroOutroLookupRequest, IntroOutroSourceResult> _lookup;

        public StubSource(
            IntroOutroDataSource source,
            Func<IntroOutroLookupRequest, IntroOutroSourceResult> lookup)
        {
            Source = source;
            _lookup = lookup;
        }

        public IntroOutroDataSource Source { get; }

        public int Calls { get; private set; }

        public Task<IntroOutroSourceResult> LookupAsync(
            IntroOutroLookupRequest request,
            string? apiKey,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_lookup(request));
        }
    }

    public class CleanupStubProxy : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }

    private sealed class StaticSettingsProvider : IIntroOutroSettingsProvider
    {
        private readonly IntroOutroSettings _settings;

        public StaticSettingsProvider(IntroOutroSettings settings) => _settings = settings;

        public IntroOutroSettings GetCurrent() => _settings;
    }
}
