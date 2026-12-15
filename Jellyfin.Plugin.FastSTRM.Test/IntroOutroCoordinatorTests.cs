using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.IntroOutro;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Model.MediaSegments;
using MediaBrowser.Model.Tasks;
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
                new IntroOutroLibraryConfiguration { LibraryId = second, UseTheIntroDb = true, UseTheOtherDb = true },
                new IntroOutroLibraryConfiguration { LibraryId = Guid.NewGuid() }
            ]
        });

        Assert.True(settings.Enabled);
        Assert.Equal(2, settings.Libraries.Count);
        Assert.Equal(
            IntroOutroSources.TheIntroDb | IntroOutroSources.TheOtherDb,
            settings.Libraries[first]);
        Assert.Equal("intro-key", settings.TheIntroDbApiKey);
        Assert.Equal(IntroOutroSettings.MaxApiKeyLength, settings.TheOtherDbApiKey.Length);
    }

    [Fact]
    public void FetchTask_HasNoDefaultTriggerAndUsesStableCategoryAndKey()
    {
        var task = new IntroOutroFetchTask(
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

    private static IntroOutroFetchCoordinator CreateCoordinator(params IIntroOutroSource[] sources)
        => new(sources, NullLogger<IntroOutroFetchCoordinator>.Instance);

    private static IntroOutroSettings Settings(bool useIntroDb, bool useOtherDb)
        => IntroOutroSettings.From(new PluginConfiguration
        {
            EnableIntroOutroFetch = true,
            IntroOutroLibraries =
            [
                new IntroOutroLibraryConfiguration
                {
                    LibraryId = Guid.NewGuid(),
                    UseTheIntroDb = useIntroDb,
                    UseTheOtherDb = useOtherDb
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
}
