using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Api;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Core;
using FastSTRM.Ratings.Models;
using FastSTRM.Ratings.Sources;
using FastSTRM.Ratings.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public class RatingsTests
{
    private sealed class FakeApplicationPaths : IApplicationPaths
    {
        public FakeApplicationPaths(string dataPath)
        {
            DataPath = dataPath;
            ProgramDataPath = dataPath;
            CachePath = Path.Combine(dataPath, "cache");
            TempDirectory = Path.Combine(dataPath, "temp");
            LogDirectoryPath = Path.Combine(dataPath, "log");
            ConfigurationDirectoryPath = Path.Combine(dataPath, "config");
            PluginConfigurationsPath = Path.Combine(dataPath, "plugins", "configurations");
            PluginsPath = Path.Combine(dataPath, "plugins");
            VirtualDataPath = "%AppDataPath%";
            WebPath = Path.Combine(dataPath, "web");
            ProgramSystemPath = dataPath;
            ImageCachePath = Path.Combine(dataPath, "cache", "images");
            SystemConfigurationFilePath = Path.Combine(dataPath, "config", "system.xml");
        }

        public string ProgramDataPath { get; }

        public string WebPath { get; }

        public string ProgramSystemPath { get; }

        public string DataPath { get; }

        public string ImageCachePath { get; }

        public string PluginsPath { get; }

        public string PluginConfigurationsPath { get; }

        public string LogDirectoryPath { get; }

        public string ConfigurationDirectoryPath { get; }

        public string SystemConfigurationFilePath { get; }

        public string CachePath { get; }

        public string TempDirectory { get; }

        public string VirtualDataPath { get; }

        public string TrickplayPath => Path.Combine(CachePath, "trickplay");

        public string BackupPath => Path.Combine(DataPath, "backups");

        public void MakeSanityCheckOrThrow()
        {
        }

        public void CreateAndCheckMarker(string path, string markerName, bool recursive)
        {
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    private sealed class StubSource : IRatingSource
    {
        private readonly Func<RatingsConfiguration, bool> _enabled;
        private readonly Func<RatingQuery, SourceContext, CancellationToken, Task<SourceResult>> _fetch;

        public StubSource(
            string key,
            int order,
            Func<RatingsConfiguration, bool> enabled,
            Func<RatingQuery, SourceContext, CancellationToken, Task<SourceResult>> fetch)
        {
            Key = key;
            Order = order;
            _enabled = enabled;
            _fetch = fetch;
        }

        public string Key { get; }

        public int Order { get; }

        public bool IsEnabled(RatingsConfiguration config) => _enabled(config);

        public Task<SourceResult> FetchAsync(RatingQuery query, SourceContext context, CancellationToken cancellationToken)
            => _fetch(query, context, cancellationToken);
    }

    private sealed class ChunkedNoLengthContent : HttpContent
    {
        private readonly byte[] _chunk;
        private readonly int _repeat;

        public ChunkedNoLengthContent(int chunkSize, int repeat)
        {
            _chunk = new byte[chunkSize];
            Array.Fill(_chunk, (byte)'a');
            _repeat = repeat;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (var index = 0; index < _repeat; index++)
            {
                await stream.WriteAsync(_chunk);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class SyncProgress : IProgress<double>
    {
        public double Value { get; private set; }

        public void Report(double value) => Value = value;
    }

    private static RatingsController CreateController()
        => new(null!, null!, new RequestThrottle(), NullLogger<RatingsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

    private static object? MapMdbList(string source, double value)
    {
        var map = typeof(MdbListSource).GetMethod("Map", BindingFlags.NonPublic | BindingFlags.Static)!;
        return map.Invoke(null, new object[] { source, value });
    }

    [Fact]
    public async Task PersistentCacheSurvivesRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-ratings-test-" + Guid.NewGuid().ToString("N"));
        var paths = new FakeApplicationPaths(directory);

        try
        {
            using (var cache = new RatingCache(paths, NullLogger<RatingCache>.Instance))
            {
                cache.Set("s1|movie|550|-|-|-", new RatingsResponse { Title = "Fight Club", TmdbId = "550" }, 720);
            }

            using var reopened = new RatingCache(paths, NullLogger<RatingCache>.Instance);
            await reopened.EnsureLoadedAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.True(reopened.TryGet("s1|movie|550|-|-|-", out var restored));
            Assert.Equal("Fight Club", restored!.Title);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void LogTextStripsControlCharactersAndTruncates()
    {
        Assert.Equal("-", RatingsLogText.Clean(null));
        Assert.Equal("-", RatingsLogText.Clean("   "));
        Assert.Equal("8.5", RatingsLogText.Clean("8.5"));
        Assert.Equal("a  b", RatingsLogText.Clean("a\r\nb"));

        var cleaned = RatingsLogText.Clean(new string('x', 500));
        Assert.Equal(201, cleaned.Length);
        Assert.EndsWith("…", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrottleBlocksAfterLimitAndSupportsDisableAndCap()
    {
        var throttle = new RequestThrottle();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.True(throttle.TryAcquire("u:alice", 3, out _));
        }

        Assert.False(throttle.TryAcquire("u:alice", 3, out var retryAfter));
        Assert.True(retryAfter >= 1);
        Assert.True(throttle.TryAcquire("u:bob", 3, out _));

        var unlimited = new RequestThrottle();
        for (var attempt = 0; attempt < 200; attempt++)
        {
            Assert.True(unlimited.TryAcquire("u:alice", 0, out _));
        }

        Assert.Equal(0, unlimited.TrackedClients);

        var capped = new RequestThrottle(maxTrackedClients: 20);
        for (var clientIndex = 0; clientIndex < 40; clientIndex++)
        {
            capped.TryAcquire("ip:10.0.0." + clientIndex, 100, out _);
        }

        Assert.True(capped.TrackedClients <= 20);
    }

    [Theory]
    [InlineData("550", "550")]
    [InlineData("tt0111161", "tt0111161")]
    [InlineData(" 1399 ", "1399")]
    [InlineData("550/../../evil", null)]
    [InlineData("1?apikey=x", null)]
    [InlineData("a\"b", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ExternalIdsAreSanitizedBeforeUrlBuilding(string? raw, string? expected)
    {
        Assert.Equal(expected, RatingQuery.SanitizeId(raw));
    }

    [Fact]
    public void SanitizeIdRejectsOverlongValues()
    {
        Assert.Null(RatingQuery.SanitizeId(new string('1', 33)));
    }

    [Fact]
    public void ExpiredEntryIsServedAsStaleAndBeyondRetentionIsPruned()
    {
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        var field = typeof(RatingCache).GetField("_items", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var items = (ConcurrentDictionary<string, RatingCacheEntry>)field.GetValue(cache)!;
        var now = DateTimeOffset.UtcNow;

        items["stale"] = new RatingCacheEntry
        {
            Value = new RatingsResponse { Title = "old" },
            FetchedAt = now.AddDays(-1),
            ExpiresAt = now.AddMinutes(-5)
        };
        items["ancient"] = new RatingCacheEntry
        {
            Value = new RatingsResponse { Title = "ancient" },
            FetchedAt = now.AddDays(-30),
            ExpiresAt = now.AddDays(-29)
        };

        Assert.False(cache.TryGet("stale", out _));
        Assert.True(cache.TryGetStale("stale", out var stale, out _));
        Assert.Equal("old", stale!.Title);

        Assert.False(cache.TryGetStale("ancient", out _, out _));
        Assert.Equal(1, cache.Prune());
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void CacheDoesNotRegressToOlderDataAndIgnoresNonPositiveTtl()
    {
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        var now = DateTimeOffset.UtcNow;

        cache.Set("zero", new RatingsResponse(), 0);
        Assert.False(cache.TryGet("zero", out _));

        cache.Set("key", new RatingsResponse { Title = "new", FetchedAt = now }, 10);
        cache.Set("key", new RatingsResponse { Title = "old", FetchedAt = now.AddMinutes(-5) }, 10);

        Assert.True(cache.TryGet("key", out var kept));
        Assert.Equal("new", kept!.Title);
    }

    [Fact]
    public void CacheKeyUsesStableSchemaAndDistinguishesSeasonEpisode()
    {
        var movieQuery = new RatingQuery { MediaType = "movie", TmdbId = "550", ImdbId = "tt0137523" };
        Assert.Equal("s1|movie|550|tt0137523|-|-", movieQuery.CacheKey());

        var episodeQuery = new RatingQuery { MediaType = "show", TmdbId = "1399", Season = 2, Episode = 5 };
        Assert.Equal("s1|show|1399|-|2|5", episodeQuery.CacheKey());
    }

    [Fact]
    public async Task CacheLoadsLegacyFlatFormatAndQuarantinesCorruptFile()
    {
        var legacyDir = Path.Combine(Path.GetTempPath(), "faststrm-ratings-legacy-" + Guid.NewGuid().ToString("N"));
        var corruptDir = Path.Combine(Path.GetTempPath(), "faststrm-ratings-corrupt-" + Guid.NewGuid().ToString("N"));

        try
        {
            var legacyPaths = new FakeApplicationPaths(legacyDir);
            var legacyRatingsDir = Path.Combine(legacyDir, "ratings");
            Directory.CreateDirectory(legacyRatingsDir);
            var now = DateTimeOffset.UtcNow;

            var legacyPayload = new Dictionary<string, RatingCacheEntry>
            {
                ["s1|movie|550|-|-|-"] = new()
                {
                    Value = new RatingsResponse
                    {
                        Title = "Fight Club",
                        Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.8, 10) }
                    },
                    FetchedAt = now,
                    ExpiresAt = now.AddHours(6)
                },
                ["v1.2.4|movie|999|-|-|-"] = new()
                {
                    Value = new RatingsResponse
                    {
                        Title = "Legacy Versioned",
                        Ratings = { RatingEntry.Create("IMDb", "IMDb", 7.1, 10) }
                    },
                    FetchedAt = now,
                    ExpiresAt = now.AddHours(6)
                }
            };

            var legacyCachePath = Path.Combine(legacyRatingsDir, "ratings-cache.json");
            await File.WriteAllTextAsync(legacyCachePath, JsonSerializer.Serialize(legacyPayload, RatingsController.JsonOptions));

            using (var cache = new RatingCache(legacyPaths, NullLogger<RatingCache>.Instance))
            {
                await cache.EnsureLoadedAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                Assert.True(cache.TryGet("s1|movie|550|-|-|-", out var kept));
                Assert.Equal("Fight Club", kept!.Title);
                Assert.False(cache.TryGet("v1.2.4|movie|999|-|-|-", out _));
            }

            var corruptPaths = new FakeApplicationPaths(corruptDir);
            var corruptRatingsDir = Path.Combine(corruptDir, "ratings");
            Directory.CreateDirectory(corruptRatingsDir);
            var corruptCachePath = Path.Combine(corruptRatingsDir, "ratings-cache.json");
            await File.WriteAllTextAsync(corruptCachePath, "{ this is broken json");

            using (var cache = new RatingCache(corruptPaths, NullLogger<RatingCache>.Instance))
            {
                await cache.EnsureLoadedAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                Assert.Equal(0, cache.Count);
                Assert.True(File.Exists(corruptCachePath + ".corrupt"));
                Assert.False(File.Exists(corruptCachePath));
            }
        }
        finally
        {
            if (Directory.Exists(legacyDir))
            {
                Directory.Delete(legacyDir, recursive: true);
            }

            if (Directory.Exists(corruptDir))
            {
                Directory.Delete(corruptDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FingerprintChangeTreatsFreshEntryAsStale()
    {
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        var response = new RatingsResponse
        {
            Title = "Inception",
            Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.8, 10) }
        };

        cache.Set("s1|movie|27205|-|-|-", response, 720, sourcesFingerprint: "fp-old");

        Assert.True(cache.TryGet("s1|movie|27205|-|-|-", "fp-old", out _));
        Assert.False(cache.TryGet("s1|movie|27205|-|-|-", "fp-new", out _));
        Assert.True(cache.TryGetStale("s1|movie|27205|-|-|-", "fp-new", out var stale, out _));
        Assert.Equal("Inception", stale!.Title);
    }

    [Fact]
    public async Task NegativeCacheIsMemoryOnlyAndNeverOverwritesRatings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-ratings-neg-" + Guid.NewGuid().ToString("N"));
        var paths = new FakeApplicationPaths(directory);
        try
        {
            using (var cache = new RatingCache(paths, NullLogger<RatingCache>.Instance))
            {
                await cache.EnsureLoadedAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
                cache.SetNegative("s1|movie|101|-|-|-", new RatingsResponse { Title = "Empty" }, 3, "fp1");
                Assert.True(cache.TryGet("s1|movie|101|-|-|-", "fp1", out _));

                cache.Set("s1|movie|202|-|-|-", new RatingsResponse
                {
                    Title = "HasScore",
                    Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.1, 10) }
                }, 60, "fp1");

                cache.SetNegative("s1|movie|202|-|-|-", new RatingsResponse { Title = "EmptyOverwrite" }, 3, "fp1");
                Assert.True(cache.TryGet("s1|movie|202|-|-|-", "fp1", out var kept));
                Assert.Equal("HasScore", kept!.Title);
                Assert.Single(kept.Ratings);

                await cache.FlushAsync(force: true);
            }

            using var reopened = new RatingCache(paths, NullLogger<RatingCache>.Instance);
            await reopened.EnsureLoadedAsync(TimeSpan.FromSeconds(2), CancellationToken.None);

            Assert.False(reopened.TryGet("s1|movie|101|-|-|-", out _));
            Assert.True(reopened.TryGet("s1|movie|202|-|-|-", out var restored));
            Assert.Equal("HasScore", restored!.Title);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void CachePerformsBatchLruEvictionKeepingHotEntries()
    {
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance, maxEntriesOverride: 10);
        for (var index = 0; index < 10; index++)
        {
            cache.Set($"k{index}", new RatingsResponse
            {
                Title = $"T{index}",
                Ratings = { RatingEntry.Create("IMDb", "IMDb", 7.0, 10) }
            }, 60);
            Thread.Sleep(2);
        }

        Assert.True(cache.TryGet("k0", out _));
        Thread.Sleep(2);

        cache.Set("k10", new RatingsResponse
        {
            Title = "T10",
            Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.0, 10) }
        }, 60);

        Assert.True(cache.Count <= 10);
        Assert.True(cache.TryGet("k0", out _));
        Assert.True(cache.TryGet("k10", out _));
        Assert.False(cache.TryGet("k1", out _));
    }

    [Fact]
    public async Task AggregatorExplainsMissingProviderIds()
    {
        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        using var aggregator = new RatingAggregator(
            http,
            cache,
            new SourceHealth(),
            NullLogger<RatingAggregator>.Instance);

        var response = await aggregator.GetAsync(
            new RatingQuery { MediaType = "movie" },
            new RatingsConfiguration(),
            CancellationToken.None);

        Assert.Contains("Provider ID", response.Message);
        Assert.Empty(response.Ratings);
    }

    [Theory]
    [InlineData(86, 8.6)]
    [InlineData(9, 0.9)]
    [InlineData(100, 10)]
    public void MdbListTmdbValueIsPercentScale(double raw, double expected)
    {
        var entry = Assert.IsType<RatingEntry>(MapMdbList("tmdb", raw));

        Assert.Equal(expected, entry.Value!.Value, 3);
        Assert.Equal(10, entry.Scale);
        Assert.Equal("show", entry.Scope);
    }

    [Fact]
    public void MdbListMapsTomatoesAudienceAlias()
    {
        var entry = Assert.IsType<RatingEntry>(MapMdbList("tomatoesaudience", 72));

        Assert.Equal("Popcornmeter", entry.Source);
        Assert.Equal(72, entry.Value);
    }

    [Fact]
    public void ShowLevelTmdbIsStrippedWhileEpisodeSurvives()
    {
        var withEpisode = new RatingsResponse();
        withEpisode.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 8.1, 10, null, 10));
        withEpisode.Ratings.Add(RatingEntry.Create("TMDb", "TMDB", 8.6, 10, null, 15, "show"));
        withEpisode.Ratings.Add(RatingEntry.Create("TMDb (Episode)", "TMDB", 8.2, 10, null, 15, "episode"));

        RatingAggregator.StripShowLevelRatings(withEpisode);

        var tmdb = Assert.Single(withEpisode.Ratings, entry => entry.Logo == "TMDB");
        Assert.Equal("TMDb (Episode)", tmdb.Source);
        Assert.Equal(2, withEpisode.Ratings.Count);

        var withoutEpisode = new RatingsResponse();
        withoutEpisode.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 8.1, 10, null, 10));
        withoutEpisode.Ratings.Add(RatingEntry.Create("TMDb", "TMDB", 8.6, 10, null, 15, "show"));

        RatingAggregator.StripShowLevelRatings(withoutEpisode);

        Assert.DoesNotContain(withoutEpisode.Ratings, entry => entry.Logo == "TMDB");
        Assert.Single(withoutEpisode.Ratings);
    }

    [Fact]
    public void RatingEntryFormatsDisplayAndSerializesToCamelCase()
    {
        Assert.Equal("8.1", RatingEntry.Create("IMDb", "IMDb", 8.12, 10).Display);
        Assert.Equal("79", RatingEntry.Create("RT", "Rotten_Tomatoes", 79, 100).Display);

        var response = new RatingsResponse();
        response.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 8.1, 10));

        var json = JsonSerializer.Serialize(response, RatingsController.JsonOptions);
        Assert.Contains("\"ratings\"", json);
        Assert.Contains("\"source\":\"IMDb\"", json);
        Assert.Contains("\"display\":\"8.1\"", json);
    }

    [Fact]
    public void SourceHealthCoolsDownAfterThresholdAndRecoversOnSuccess()
    {
        var health = new SourceHealth();
        var logger = NullLogger.Instance;

        Assert.True(health.IsAvailable("douban"));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            health.Report("douban", success: false, threshold: 3, cooldownMinutes: 10, logger);
        }

        Assert.False(health.IsAvailable("douban"));
        Assert.True(health.Snapshot().ContainsKey("douban"));

        health.Report("douban", success: true, threshold: 3, cooldownMinutes: 10, logger);
        Assert.True(health.IsAvailable("douban"));
    }

    [Fact]
    public void EmbeddedLogosAndClientScriptAreServedWithExpectedHeaders()
    {
        Assert.Equal(21, RatingsController.EmbeddedLogoNames.Count);

        var logoResult = CreateController().GetLogo("douban");
        var logoFile = Assert.IsType<FileContentResult>(logoResult);
        Assert.Equal("image/png", logoFile.ContentType);
        Assert.True(logoFile.FileContents.Length > 500);

        Assert.IsType<BadRequestObjectResult>(CreateController().GetLogo("../appsettings"));
        Assert.IsType<BadRequestObjectResult>(CreateController().GetLogo("logo.png"));
        Assert.IsType<NotFoundObjectResult>(CreateController().GetLogo("not_a_logo"));

        var unversionedController = CreateController();
        var unversionedFile = Assert.IsType<FileContentResult>(unversionedController.GetClientScript());
        Assert.Equal("application/javascript; charset=utf-8", unversionedFile.ContentType);
        Assert.Equal("public, max-age=300", unversionedController.Response.Headers["Cache-Control"].ToString());
        Assert.Contains("__jellyfinRatingsLoaded", Encoding.UTF8.GetString(unversionedFile.FileContents));

        var versionedController = CreateController();
        var versionedFile = Assert.IsType<FileContentResult>(versionedController.GetClientScript("1.3.0"));
        Assert.True(versionedFile.FileContents.Length > 100);
        Assert.Equal("public, max-age=604800, immutable", versionedController.Response.Headers["Cache-Control"].ToString());
    }

    [Fact]
    public void ClientConfigExposesNoSecrets()
    {
        var result = CreateController().GetClientConfig();
        var content = Assert.IsType<ContentResult>(result);
        var json = content.Content!;

        Assert.Contains("hideBuiltInRatings", json);
        Assert.DoesNotContain("ApiKey", json, StringComparison.OrdinalIgnoreCase);

        var dto = JsonSerializer.Deserialize<ClientConfigDto>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(dto);
        Assert.True(dto!.MaxRatingsPerItem > 0);
    }

    [Fact]
    public async Task ClearCacheEndpointClearsMemoryAndPersistsEmptyFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-ratings-clear-" + Guid.NewGuid().ToString("N"));
        var paths = new FakeApplicationPaths(directory);
        try
        {
            using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
            using var cache = new RatingCache(paths, NullLogger<RatingCache>.Instance);
            await cache.EnsureLoadedAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
            var wikidata = new WikidataHelper(http);
            using var aggregator = new RatingAggregator(http, cache, new SourceHealth(), wikidata, NullLogger<RatingAggregator>.Instance);

            cache.Set("s1|movie|550|-|-|-", new RatingsResponse
            {
                Title = "Fight Club",
                Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.8, 10) }
            }, 60);
            await cache.FlushAsync(force: true);
            Assert.Equal(1, cache.Count);

            var controller = new RatingsController(null!, aggregator, new RequestThrottle(), NullLogger<RatingsController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var result = await controller.ClearCache(CancellationToken.None);
            var file = Assert.IsType<FileContentResult>(result);
            var json = Encoding.UTF8.GetString(file.FileContents);
            Assert.Contains("\"cleared\":1", json);
            Assert.Equal(0, cache.Count);

            using var reopened = new RatingCache(paths, NullLogger<RatingCache>.Instance);
            await reopened.EnsureLoadedAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
            Assert.Equal(0, reopened.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AggregatorDeduplicatesConcurrentRequestsAndReleasesInFlight()
    {
        var fetchCalls = 0;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var mdblist = new StubSource(
            "mdblist",
            10,
            config => config.EnableMdbList,
            async (_, _, ct) =>
            {
                Interlocked.Increment(ref fetchCalls);
                await gate.Task.WaitAsync(ct);
                var result = new SourceResult { Title = "Dune", Year = 2021 };
                result.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 8.0, 10));
                return result;
            });

        var tmdb = new StubSource("tmdb", 5, _ => false, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var registry = new SourceRegistry(tmdb, mdblist, new IRatingSource[] { tmdb, mdblist });

        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        using var aggregator = new RatingAggregator(http, cache, new SourceHealth(), NullLogger<RatingAggregator>.Instance, new WikidataHelper(http), registry);

        var config = new RatingsConfiguration { EnableMdbList = true, EnableTmdb = false, CacheMinutes = 60 };
        var query = new RatingQuery { MediaType = "movie", TmdbId = "438631" };

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => aggregator.GetAsync(query, config, CancellationToken.None))
            .ToArray();

        await Task.Delay(30);
        gate.SetResult(true);
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, fetchCalls);
        Assert.Equal(0, aggregator.InFlightCount);
        Assert.All(responses, item => Assert.Single(item.Ratings));
    }

    [Fact]
    public async Task AggregatorGraceTimeoutReturnsPartialAndBackfillsWithoutDuplicateMerge()
    {
        var slowGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var mdblist = new StubSource(
            "mdblist",
            10,
            config => config.EnableMdbList,
            (_, _, _) =>
            {
                var result = new SourceResult { Title = "Matrix", Year = 1999 };
                result.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 8.7, 10, null, 10));
                return Task.FromResult(result);
            });

        var fastEnrichment = new StubSource(
            "kinopoisk",
            110,
            config => config.EnableKinopoisk,
            (_, _, _) =>
            {
                var result = new SourceResult { Error = "kinopoisk-note" };
                result.Ratings.Add(RatingEntry.Create("Kinopoisk", "kinopoisk", 8.5, 10, null, 110));
                return Task.FromResult(result);
            });

        var slowEnrichment = new StubSource(
            "douban",
            120,
            config => config.EnableDouban,
            async (_, _, ct) =>
            {
                await slowGate.Task.WaitAsync(ct);
                var result = new SourceResult();
                result.Ratings.Add(RatingEntry.Create("Douban", "douban", 91, 100, null, 120));
                return result;
            });

        var tmdb = new StubSource("tmdb", 5, _ => false, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var registry = new SourceRegistry(tmdb, mdblist, new IRatingSource[] { tmdb, mdblist, fastEnrichment, slowEnrichment });

        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        using var aggregator = new RatingAggregator(http, cache, new SourceHealth(), NullLogger<RatingAggregator>.Instance, new WikidataHelper(http), registry);

        var config = new RatingsConfiguration
        {
            EnableMdbList = true,
            EnableTmdb = false,
            EnableKinopoisk = true,
            EnableDouban = true,
            ExposeErrors = true,
            EnrichmentGraceMs = 80,
            CacheMinutes = 60
        };
        var query = new RatingQuery { MediaType = "movie", TmdbId = "603", Title = "Matrix", Year = 1999 };

        var partial = await aggregator.GetAsync(query, config, CancellationToken.None);
        Assert.True(partial.Partial);
        Assert.Equal(2, partial.Ratings.Count);
        Assert.Contains("\"partial\":true", JsonSerializer.Serialize(partial, RatingsController.JsonOptions));

        slowGate.SetResult(true);
        await Task.Delay(80);

        var full = await aggregator.GetAsync(query, config, CancellationToken.None);
        Assert.Null(full.Partial);
        Assert.True(full.FromCache);
        Assert.Equal(3, full.Ratings.Count);
        Assert.Single(full.Errors, err => err == "kinopoisk-note");
        Assert.DoesNotContain("\"partial\"", JsonSerializer.Serialize(full, RatingsController.JsonOptions));
    }

    [Fact]
    public async Task AggregatorSkipsImdbResolutionWhenNoEnrichmentNeedsIt()
    {
        var resolveCalls = 0;
        var mdblist = new StubSource(
            "mdblist",
            10,
            config => config.EnableMdbList,
            (_, _, _) =>
            {
                var result = new SourceResult { Title = "Solo", Year = 2018 };
                result.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 6.9, 10));
                return Task.FromResult(result);
            });
        var tmdb = new StubSource("tmdb", 5, config => config.EnableTmdb, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var registry = new SourceRegistry(
            tmdb,
            mdblist,
            new IRatingSource[] { tmdb, mdblist },
            (_, _, _) =>
            {
                Interlocked.Increment(ref resolveCalls);
                return Task.FromResult<string?>("tt3778644");
            });

        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        using var aggregator = new RatingAggregator(http, cache, new SourceHealth(), NullLogger<RatingAggregator>.Instance, new WikidataHelper(http), registry);

        var config = new RatingsConfiguration { EnableMdbList = true, EnableTmdb = true, CacheMinutes = 60 };
        var query = new RatingQuery { MediaType = "movie", TmdbId = "348350" };

        var result = await aggregator.GetAsync(query, config, CancellationToken.None);
        Assert.Single(result.Ratings);
        Assert.Equal(0, resolveCalls);
        Assert.Null(query.ImdbId);
    }

    [Fact]
    public async Task Http429DoesNotTriggerSourceHealthCooldown()
    {
        var douban = new StubSource(
            "douban",
            120,
            config => config.EnableDouban,
            (_, _, _) => Task.FromResult(SourceResult.Failed("douban: HTTP 429", 429)));
        var mdblist = new StubSource("mdblist", 10, _ => false, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var tmdb = new StubSource("tmdb", 5, _ => false, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var registry = new SourceRegistry(tmdb, mdblist, new IRatingSource[] { tmdb, mdblist, douban });

        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        var health = new SourceHealth();
        using var aggregator = new RatingAggregator(http, cache, health, NullLogger<RatingAggregator>.Instance, new WikidataHelper(http), registry);

        var config = new RatingsConfiguration
        {
            EnableMdbList = false,
            EnableTmdb = false,
            EnableDouban = true,
            FailureThreshold = 2,
            CacheMinutes = 0
        };

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await aggregator.GetAsync(new RatingQuery { MediaType = "movie", TmdbId = (100 + attempt).ToString() }, config, CancellationToken.None);
        }

        Assert.True(health.IsAvailable("douban"));
    }

    [Fact]
    public async Task WikidataCombinedQueryParsesAllIdsAndDeduplicatesRequests()
    {
        var calls = 0;
        const string SparqlJson = """
        {
          "results": {
            "bindings": [
              {
                "anilist": { "type": "literal", "value": "21519" },
                "rtid": { "type": "literal", "value": "m/your_name_2017" },
                "douban": { "type": "literal", "value": "26683290" },
                "film": { "type": "literal", "value": "https://www.allocine.fr/film/fichefilm_gen_cfilm=249877.html" }
              }
            ]
          }
        }
        """;

        using var http = new RatingsHttp(
            NullLogger<RatingsHttp>.Instance,
            _ => new StubHttpMessageHandler(async (_, ct) =>
            {
                Interlocked.Increment(ref calls);
                await Task.Delay(30, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(SparqlJson, Encoding.UTF8, "application/sparql-results+json")
                };
            }));

        var wikidata = new WikidataHelper(http);
        var config = new RatingsConfiguration();

        var aniTask = wikidata.GetAniListIdAsync("tt5311514", config, NullLogger.Instance, CancellationToken.None);
        var rtTask = wikidata.GetRottenTomatoesIdAsync("tt5311514", config, NullLogger.Instance, CancellationToken.None);
        var doubanTask = wikidata.GetDoubanIdAsync("tt5311514", config, NullLogger.Instance, CancellationToken.None);
        var allocineTask = wikidata.GetAllocineIdAsync("tt5311514", config, NullLogger.Instance, CancellationToken.None);

        await Task.WhenAll(aniTask, rtTask, doubanTask, allocineTask);

        Assert.Equal(1, calls);
        Assert.Equal("21519", await aniTask);
        Assert.Equal("m/your_name_2017", await rtTask);
        Assert.Equal("26683290", await doubanTask);
        var (allocineId, isFilm) = await allocineTask;
        Assert.Equal("249877", allocineId);
        Assert.True(isFilm);
        Assert.Equal(1, wikidata.Count);

        var cachedDouban = await wikidata.GetDoubanIdAsync("tt5311514", config, NullLogger.Instance, CancellationToken.None);
        Assert.Equal("26683290", cachedDouban);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RatingsHttpReplacesClientOnProxyChangeAndEnforcesResponseLimit()
    {
        var createdProxies = new List<string>();
        using var http = new RatingsHttp(
            NullLogger<RatingsHttp>.Instance,
            proxy =>
            {
                createdProxies.Add(proxy);
                return new StubHttpMessageHandler((request, _) =>
                {
                    if (request.RequestUri!.AbsolutePath.Contains("big-header"))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(new string('x', 8192), Encoding.UTF8, "text/plain")
                        });
                    }

                    if (request.RequestUri.AbsolutePath.Contains("big-chunked"))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ChunkedNoLengthContent(1024, 8)
                        });
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
                    });
                });
            },
            maxResponseBytes: 4096);

        var directConfig = new RatingsConfiguration { HttpProxy = string.Empty };
        var okResult = await http.GetAsync("https://example.test/ok", directConfig, NullLogger.Instance);
        Assert.True(okResult.Ok);
        Assert.Equal(string.Empty, http.CurrentProxy);

        var tooBigHeader = await http.GetAsync("https://example.test/big-header", directConfig, NullLogger.Instance);
        Assert.False(tooBigHeader.Ok);
        Assert.Equal("response too large", tooBigHeader.Error);

        var tooBigChunked = await http.GetAsync("https://example.test/big-chunked", directConfig, NullLogger.Instance);
        Assert.False(tooBigChunked.Ok);
        Assert.Equal("response too large", tooBigChunked.Error);

        var proxyConfig = new RatingsConfiguration { HttpProxy = "http://127.0.0.1:7890" };
        var proxyResult = await http.GetAsync("https://example.test/ok", proxyConfig, NullLogger.Instance);
        Assert.True(proxyResult.Ok);
        Assert.Equal("http://127.0.0.1:7890", http.CurrentProxy);
        Assert.Equal(2, createdProxies.Count);
        Assert.Equal(1, http.RetiredClientCount);
    }

    [Fact]
    public async Task CachePrewarmTaskSkipsCachedItemsAndRespectsMaxLimit()
    {
        var fetchedIds = new List<string>();
        var mdblist = new StubSource(
            "mdblist",
            10,
            config => config.EnableMdbList,
            (query, _, _) =>
            {
                lock (fetchedIds)
                {
                    fetchedIds.Add(query.TmdbId ?? string.Empty);
                }

                var result = new SourceResult { Title = query.Title };
                result.Ratings.Add(RatingEntry.Create("IMDb", "IMDb", 7.8, 10));
                return Task.FromResult(result);
            });
        var tmdb = new StubSource("tmdb", 5, _ => false, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var registry = new SourceRegistry(tmdb, mdblist, new IRatingSource[] { tmdb, mdblist });

        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        using var aggregator = new RatingAggregator(http, cache, new SourceHealth(), NullLogger<RatingAggregator>.Instance, new WikidataHelper(http), registry);

        var config = new RatingsConfiguration
        {
            EnableMdbList = true,
            EnableTmdb = false,
            CacheMinutes = 60,
            PrewarmMaxItems = 10,
            PrewarmConcurrency = 2
        };

        var cachedKey = new RatingQuery { MediaType = "movie", TmdbId = "1" }.CacheKey();
        cache.Set(cachedKey, new RatingsResponse
        {
            Title = "AlreadyCached",
            Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.5, 10) }
        }, 60, config.ComputeSourcesFingerprint());

        var allItems = Enumerable.Range(1, 15)
            .Select(index => (BaseItem)new Movie { Id = Guid.NewGuid(), Name = "Movie " + index })
            .ToList();

        var queryMap = allItems.Select((item, idx) => (item, number: idx + 1))
            .ToDictionary(
                pair => pair.item.Id,
                pair => new RatingQuery
                {
                    ItemId = pair.item.Id,
                    MediaType = "movie",
                    TmdbId = pair.number == 2 ? null : pair.number.ToString(),
                    Title = pair.item.Name
                });

        var task = new RatingsCachePrewarmTask(
            (start, limit) => allItems.Skip(start).Take(limit).ToList(),
            item => queryMap[item.Id],
            aggregator,
            NullLogger<RatingsCachePrewarmTask>.Instance,
            () => config,
            TimeSpan.Zero);

        Assert.Equal("FastSTRM", task.Category);
        Assert.Empty(task.GetDefaultTriggers());

        var progress = new SyncProgress();
        await task.ExecuteAsync(progress, CancellationToken.None);

        Assert.Equal(10, fetchedIds.Count);
        Assert.DoesNotContain("1", fetchedIds);
        Assert.DoesNotContain(string.Empty, fetchedIds);
        Assert.Equal(100.0, progress.Value);
    }

    [Fact]
    public async Task AggregatorDisposeCancelsRunningBackgroundRevalidation()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var mdblist = new StubSource(
            "mdblist",
            10,
            config => config.EnableMdbList,
            async (_, _, ct) =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult(true);
                    throw;
                }

                return SourceResult.Empty();
            });
        var tmdb = new StubSource("tmdb", 5, _ => false, (_, _, _) => Task.FromResult(SourceResult.Empty()));
        var registry = new SourceRegistry(tmdb, mdblist, new IRatingSource[] { tmdb, mdblist });

        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        var aggregator = new RatingAggregator(http, cache, new SourceHealth(), NullLogger<RatingAggregator>.Instance, new WikidataHelper(http), registry);

        var config = new RatingsConfiguration { EnableMdbList = true, EnableTmdb = false, CacheMinutes = 60 };
        var query = new RatingQuery { MediaType = "movie", TmdbId = "550" };
        cache.Set(query.CacheKey(), new RatingsResponse
        {
            Title = "Old",
            Ratings = { RatingEntry.Create("IMDb", "IMDb", 8.0, 10) }
        }, 60, sourcesFingerprint: "old-fp");

        var stale = await aggregator.GetAsync(query, config, CancellationToken.None);
        Assert.True(stale.FromCache);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        aggregator.Dispose();

        Assert.True(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task CacheMaintenanceTaskPrunesAllCaches()
    {
        using var http = new RatingsHttp(NullLogger<RatingsHttp>.Instance);
        using var cache = new RatingCache(null, NullLogger<RatingCache>.Instance);
        var throttle = new RequestThrottle(maxTrackedClients: 20);
        var wikidata = new WikidataHelper(http);
        var task = new RatingsCacheMaintenanceTask(cache, throttle, wikidata, NullLogger<RatingsCacheMaintenanceTask>.Instance);

        Assert.Equal("FastSTRM", task.Category);
        Assert.Single(task.GetDefaultTriggers());

        var progress = new SyncProgress();
        await task.ExecuteAsync(progress, CancellationToken.None);
        Assert.Equal(100.0, progress.Value);
    }
}
