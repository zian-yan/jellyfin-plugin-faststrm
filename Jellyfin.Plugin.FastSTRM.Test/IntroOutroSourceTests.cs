using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.IntroOutro;
using Jellyfin.Database.Implementations.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public class IntroOutroSourceTests
{
    private static readonly long TicksPerMs = TimeSpan.TicksPerMillisecond;

    [Fact]
    public async Task TheIntroDb_UsesTvdbForNonDefaultOrderAndParsesAllSupportedTypes()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "intro": [{"start_ms": null, "end_ms": 90000}],
              "recap": [{"start_ms": 1000, "end_ms": 20000}],
              "credits": [{"start_ms": 1700000, "end_ms": null}],
              "preview": [{"start_ms": 1750000, "end_ms": 1800000}]
            }
            """));
        var source = CreateIntroDb(handler);
        var request = new IntroOutroLookupRequest
        {
            ItemId = Guid.NewGuid(),
            Kind = IntroOutroMediaKind.Episode,
            TvdbId = "123",
            TmdbId = "456",
            ImdbId = "tt1234567",
            SeasonNumber = 2,
            EpisodeNumber = 3,
            DisplayOrder = "dvd",
            RuntimeTicks = TimeSpan.FromMinutes(30).Ticks
        };

        var result = await source.LookupAsync(request, "secret-key", CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        var captured = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, captured.Method);
        Assert.Contains("tvdb_id=123", captured.Query);
        Assert.DoesNotContain("tmdb_id=", captured.Query);
        Assert.Contains("season=2", captured.Query);
        Assert.Contains("episode=3", captured.Query);
        Assert.Contains("mapping=dvd", captured.Query);
        Assert.Contains("duration_ms=1800000", captured.Query);
        Assert.Equal("Bearer secret-key", captured.Authorization);
        Assert.Equal(4, result.Ranges.Count);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Intro
            && range.StartTicks is null
            && range.EndTicks == 90000 * TicksPerMs);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Outro
            && range.StartTicks == 1700000 * TicksPerMs
            && range.EndTicks is null);
        Assert.Contains(result.Ranges, range => range.Type == MediaSegmentType.Recap);
        Assert.Contains(result.Ranges, range => range.Type == MediaSegmentType.Preview);
    }

    [Fact]
    public async Task TheIntroDb_PrefersTmdbForDefaultOrderMoviesAndEpisodes()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateIntroDb(handler);

        await source.LookupAsync(
            EpisodeRequest(tmdbId: "456", displayOrder: "aired"),
            null,
            CancellationToken.None);
        await source.LookupAsync(MovieRequest(tmdbId: "789"), null, CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("tmdb_id=456", handler.Requests[0].Query);
        Assert.DoesNotContain("tvdb_id=", handler.Requests[0].Query);
        Assert.DoesNotContain("mapping=", handler.Requests[0].Query);
        Assert.Contains("tmdb_id=789", handler.Requests[1].Query);
        Assert.DoesNotContain("tvdb_id=", handler.Requests[1].Query);
    }

    [Fact]
    public async Task TheIntroDb_RejectsNonDefaultOrderWithoutTvdbBeforeCallingTheApi()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateIntroDb(handler);
        var request = EpisodeRequest(tmdbId: "456", displayOrder: "absolute", tvdbId: null);

        var result = await source.LookupAsync(request, null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TheIntroDb_DoesNotSendAuthorizationWithoutAKey()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateIntroDb(handler);

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        Assert.Empty(result.Ranges);
        Assert.Null(Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task TheIntroDb_TreatsNotFoundAsCompleteNoData()
    {
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var source = CreateIntroDb(handler);

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        Assert.Empty(result.Ranges);
    }

    [Fact]
    public async Task TheIntroDb_ReturnsInconclusiveForServerError()
    {
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var source = CreateIntroDb(handler);

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, result.Outcome);
        Assert.Empty(result.Ranges);
    }

    [Fact]
    public async Task TheIntroDb_ReportsDailyLimitWithResetHeader()
    {
        var handler = new RecordingHandler((_, _) =>
        {
            var response = Json(HttpStatusCode.TooManyRequests, "{}");
            response.Headers.TryAddWithoutValidation("X-UsageLimit-Reset", "3600");
            return response;
        });
        var source = CreateIntroDb(handler);
        var before = DateTimeOffset.UtcNow;

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.DailyLimitReached, result.Outcome);
        Assert.NotNull(result.ResetAt);
        Assert.True(result.ResetAt > before.AddMinutes(30));
    }

    [Fact]
    public async Task TheIntroDb_ReportsDailyLimitFromUsageCode()
    {
        var handler = new RecordingHandler((_, _) => Json(
            HttpStatusCode.TooManyRequests,
            """{"code":"usage_limit_exceeded"}"""));
        var source = CreateIntroDb(handler);
        var before = DateTimeOffset.UtcNow;

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.DailyLimitReached, result.Outcome);
        Assert.NotNull(result.ResetAt);
        Assert.True(result.ResetAt > before.AddHours(1));
    }

    [Fact]
    public async Task TheIntroDb_DoesNotTreatShortRateLimitAsDailyLimit()
    {
        var handler = new RecordingHandler((_, _) => Json(
            HttpStatusCode.TooManyRequests,
            """{"code":"rate_limit_exceeded"}"""));
        var source = CreateIntroDb(handler);

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, result.Outcome);
        Assert.Null(result.ResetAt);
    }

    [Fact]
    public async Task TheIntroDb_OmitsDurationWhenRuntimeIsUnknown()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateIntroDb(handler);

        var result = await source.LookupAsync(
            MovieRequest(tmdbId: "999", runtimeSeconds: 0),
            null,
            CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        Assert.DoesNotContain("duration_ms=", Assert.Single(handler.Requests).Query);
    }

    [Fact]
    public async Task TheOtherDb_SelectsClosestVersionMapsFiveTypesAndIgnoresOtherMarkers()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "has_more": false,
              "items": [
                {
                  "video_type": "tv",
                  "version_runtime": 1300,
                  "base_video_season": {"season_number": 1},
                  "base_video_episode": {"episode_number": 2},
                  "marker": []
                },
                {
                  "video_type": "tv",
                  "version_runtime": 1000.5,
                  "base_video_season": {"season_number": 1},
                  "base_video_episode": {"episode_number": 2},
                  "marker": [
                    {"marker_type": "intro", "time_start": 10.5, "time_end": 40},
                    {"marker_type": "recap", "time_start": 1, "time_end": 9},
                    {"marker_type": "credits", "time_start": 940, "time_end": 990},
                    {"marker_type": "preview", "time_start": 991, "time_end": 1000},
                    {"marker_type": "advertisement", "time_start": 500, "time_end": 530},
                    {"marker_type": "chapter", "time_start": 700, "time_end": null}
                  ]
                }
              ]
            }
            """));
        var source = CreateOtherDb(handler);
        var request = EpisodeRequest(tmdbId: "999", displayOrder: null, runtimeSeconds: 1000);

        var result = await source.LookupAsync(request, "other-key", CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        var captured = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal("Bearer other-key", captured.Authorization);
        using var payload = JsonDocument.Parse(captured.Body!);
        Assert.Equal("tmdb_id_tv", payload.RootElement.GetProperty("platform_type").GetString());
        Assert.Equal("999", payload.RootElement.GetProperty("platform_value").GetString());
        Assert.Equal(1, payload.RootElement.GetProperty("season_number").GetInt32());
        Assert.Equal(2, payload.RootElement.GetProperty("episode_number").GetInt32());
        Assert.Equal(1, payload.RootElement.GetProperty("page").GetInt32());
        Assert.Equal(30, payload.RootElement.GetProperty("page_size").GetInt32());
        Assert.Contains(
            payload.RootElement.GetProperty("includes").EnumerateArray().Select(item => item.GetString()),
            value => value == "marker");

        Assert.Equal(5, result.Ranges.Count);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Commercial
            && range.StartTicks == TimeSpan.FromSeconds(500).Ticks
            && range.EndTicks == TimeSpan.FromSeconds(530).Ticks);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Intro
            && range.StartTicks == TimeSpan.FromSeconds(10.5).Ticks);
        Assert.DoesNotContain(result.Ranges, range => range.Type == MediaSegmentType.Unknown);
    }

    [Fact]
    public async Task TheOtherDb_RejectsEquallyCloseVersionsWithDifferentMarkers()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "has_more": false,
              "items": [
                {
                  "video_type": "movie",
                  "version_runtime": 1000,
                  "marker": [{"marker_type": "intro", "time_start": 1, "time_end": 2}]
                },
                {
                  "video_type": "movie",
                  "version_runtime": 1000,
                  "marker": [{"marker_type": "intro", "time_start": 5, "time_end": 6}]
                }
              ]
            }
            """));
        var source = CreateOtherDb(handler);

        var result = await source.LookupAsync(MovieRequest(tmdbId: "999", runtimeSeconds: 1000), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, result.Outcome);
    }

    [Fact]
    public async Task TheOtherDb_ScansPagesBeforeDeciding()
    {
        var handler = new RecordingHandler((_, body) =>
        {
            using var document = JsonDocument.Parse(body!);
            var page = document.RootElement.GetProperty("page").GetInt32();
            return page == 1
                ? Json(HttpStatusCode.OK, """
                    {
                      "has_more": true,
                      "items": [
                        {
                          "video_type": "movie",
                          "version_runtime": 2000,
                          "marker": [{"marker_type": "intro", "time_start": 1, "time_end": 2}]
                        }
                      ]
                    }
                    """)
                : Json(HttpStatusCode.OK, """
                    {
                      "has_more": false,
                      "items": [
                        {
                          "video_type": "movie",
                          "version_runtime": 1000,
                          "marker": [{"marker_type": "credits", "time_start": 900, "time_end": 990}]
                        }
                      ]
                    }
                    """);
        });
        var source = CreateOtherDb(handler);

        var result = await source.LookupAsync(MovieRequest(tmdbId: "999", runtimeSeconds: 1000), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(result.Ranges, range => range.Type == MediaSegmentType.Outro);
    }

    [Fact]
    public async Task TheOtherDb_RequiresTmdbAndDefaultOrderWithoutCallingTheApi()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateOtherDb(handler);

        var missingTmdb = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);
        var nonDefaultOrder = await source.LookupAsync(
            EpisodeRequest(tmdbId: "999", displayOrder: "dvd"),
            null,
            CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, missingTmdb.Outcome);
        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, nonDefaultOrder.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TheOtherDb_ReportsDailyLimitFromResponse()
    {
        var handler = new RecordingHandler((_, _) =>
        {
            var response = Json(
                HttpStatusCode.TooManyRequests,
                """{"message":"每日请求次数已达上限"}""");
            response.Headers.TryAddWithoutValidation("Retry-After", "7200");
            return response;
        });
        var source = CreateOtherDb(handler);
        var before = DateTimeOffset.UtcNow;

        var result = await source.LookupAsync(MovieRequest(tmdbId: "999"), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.DailyLimitReached, result.Outcome);
        Assert.NotNull(result.ResetAt);
        Assert.True(result.ResetAt > before.AddHours(1));
    }

    [Fact]
    public async Task TheOtherDb_UsesTheOnlyVersionWhenRuntimeIsUnknown()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "has_more": false,
              "items": [
                {
                  "video_type": "movie",
                  "version_runtime": 1000,
                  "marker": [{"marker_type": "intro", "time_start": 1, "time_end": 5}]
                }
              ]
            }
            """));
        var source = CreateOtherDb(handler);

        var result = await source.LookupAsync(
            MovieRequest(tmdbId: "999", runtimeSeconds: 0),
            null,
            CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        Assert.Contains(result.Ranges, range => range.Type == MediaSegmentType.Intro);
    }

    [Fact]
    public async Task TheOtherDb_ReturnsAmbiguousVersionWhenRuntimeIsUnknown()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "has_more": false,
              "items": [
                {
                  "video_type": "movie",
                  "version_runtime": 1000,
                  "marker": [{"marker_type": "intro", "time_start": 1, "time_end": 5}]
                },
                {
                  "video_type": "movie",
                  "version_runtime": 1100,
                  "marker": [{"marker_type": "intro", "time_start": 2, "time_end": 6}]
                }
              ]
            }
            """));
        var source = CreateOtherDb(handler);

        var result = await source.LookupAsync(
            MovieRequest(tmdbId: "999", runtimeSeconds: 0),
            null,
            CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.AmbiguousVersion, result.Outcome);
    }

    [Fact]
    public async Task TheIntroDb_IgnoresInvalidAuthorizationCharactersInsteadOfThrowing()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateIntroDb(handler);

        var result = await source.LookupAsync(
            MovieRequest(),
            "bad\r\nkey",
            CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        Assert.Null(Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task IntroDb_QueriesEpisodeByImdbAndParsesMsAndSecFallback()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "imdb_id": "tt0903747",
              "media_type": "tv",
              "is_movie": false,
              "season": 1,
              "episode": 2,
              "intro": {"start_ms": 2500, "end_ms": 58000, "start_sec": 2.5, "end_sec": 58},
              "recap": {"start_sec": 1.5, "end_sec": 20.25},
              "outro": {"start_ms": 1700000, "end_ms": 1790000},
              "post_credits": {"start_ms": 1790000, "end_ms": 1800000}
            }
            """));
        var source = CreateIntroDbApp(handler);
        var request = new IntroOutroLookupRequest
        {
            ItemId = Guid.NewGuid(),
            Kind = IntroOutroMediaKind.Episode,
            ImdbId = " TT0903747 ",
            SeasonNumber = 1,
            EpisodeNumber = 2,
            DisplayOrder = "aired",
            RuntimeTicks = TimeSpan.FromMinutes(30).Ticks
        };

        var result = await source.LookupAsync(request, "ignored-key", CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        var captured = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, captured.Method);
        Assert.StartsWith("https://api.introdb.app/segments?", captured.Uri, StringComparison.Ordinal);
        Assert.Contains("imdb_id=tt0903747", captured.Query);
        Assert.Contains("season=1", captured.Query);
        Assert.Contains("episode=2", captured.Query);
        Assert.DoesNotContain("is_movie=", captured.Query);
        Assert.Null(captured.Authorization);
        Assert.Equal(3, result.Ranges.Count);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Intro
            && range.StartTicks == 2500 * TicksPerMs
            && range.EndTicks == 58000 * TicksPerMs);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Recap
            && range.StartTicks == 1500 * TicksPerMs
            && range.EndTicks == 20250 * TicksPerMs);
        Assert.Contains(result.Ranges, range =>
            range.Type == MediaSegmentType.Outro
            && range.StartTicks == 1700000 * TicksPerMs
            && range.EndTicks == 1790000 * TicksPerMs);
    }

    [Fact]
    public async Task IntroDb_QueriesMovieWithIsMovieFlag()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, """
            {
              "imdb_id": "tt0371746",
              "media_type": "movie",
              "is_movie": true,
              "intro": null,
              "recap": null,
              "outro": {"start_ms": 7140000, "end_ms": 7560000}
            }
            """));
        var source = CreateIntroDbApp(handler);

        var result = await source.LookupAsync(MovieRequest(), null, CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Complete, result.Outcome);
        var captured = Assert.Single(handler.Requests);
        Assert.Contains("imdb_id=tt1234567", captured.Query);
        Assert.Contains("is_movie=true", captured.Query);
        Assert.DoesNotContain("season=", captured.Query);
        Assert.DoesNotContain("episode=", captured.Query);
        var outro = Assert.Single(result.Ranges);
        Assert.Equal(MediaSegmentType.Outro, outro.Type);
        Assert.Equal(7140000 * TicksPerMs, outro.StartTicks);
        Assert.Equal(7560000 * TicksPerMs, outro.EndTicks);
    }

    [Fact]
    public async Task IntroDb_ValidatesImdbIdOrderAndEpisodeNumbersBeforeCallingTheApi()
    {
        var handler = new RecordingHandler((_, _) => Json(HttpStatusCode.OK, "{}"));
        var source = CreateIntroDbApp(handler);

        var missingImdb = await source.LookupAsync(
            MovieRequest() with { ImdbId = "1234567" },
            null,
            CancellationToken.None);
        var nonDefaultOrder = await source.LookupAsync(
            EpisodeRequest(tmdbId: "456", displayOrder: "dvd") with { ImdbId = "tt1234567" },
            null,
            CancellationToken.None);
        var zeroSeason = await source.LookupAsync(
            EpisodeRequest(tmdbId: "456", displayOrder: null) with { ImdbId = "tt1234567", SeasonNumber = 0 },
            null,
            CancellationToken.None);

        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, missingImdb.Outcome);
        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, nonDefaultOrder.Outcome);
        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, zeroSeason.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task IntroDb_HandlesNotFoundServerErrorAndDailyLimit()
    {
        var notFoundHandler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var notFound = await CreateIntroDbApp(notFoundHandler).LookupAsync(MovieRequest(), null, CancellationToken.None);
        Assert.Equal(IntroOutroSourceOutcome.Complete, notFound.Outcome);
        Assert.Empty(notFound.Ranges);

        var errorHandler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway));
        var serverError = await CreateIntroDbApp(errorHandler).LookupAsync(MovieRequest(), null, CancellationToken.None);
        Assert.Equal(IntroOutroSourceOutcome.Inconclusive, serverError.Outcome);

        var limitHandler = new RecordingHandler((_, _) =>
        {
            var response = Json(HttpStatusCode.TooManyRequests, "{\"error\":\"daily limit reached\"}");
            response.Headers.Add("X-RateLimit-Reset", "3600");
            return response;
        });
        var dailyLimit = await CreateIntroDbApp(limitHandler).LookupAsync(MovieRequest(), null, CancellationToken.None);
        Assert.Equal(IntroOutroSourceOutcome.DailyLimitReached, dailyLimit.Outcome);
        Assert.NotNull(dailyLimit.ResetAt);
    }

    [Fact]
    public void ResetHeaderDistinguishesUnixTimestampsFromRelativeSeconds()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var epoch = now.AddHours(2).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        var fromEpoch = IntroOutroHttpTransport.ConvertResetHeaderToWait(
            double.Parse(epoch, System.Globalization.CultureInfo.InvariantCulture),
            now);
        var fromRelative = IntroOutroHttpTransport.ConvertResetHeaderToWait(3600, now);

        Assert.Equal(TimeSpan.FromHours(2), fromEpoch);
        Assert.Equal(TimeSpan.FromHours(1), fromRelative);
    }

    private static IntroOutroLookupRequest MovieRequest(string? tmdbId = null, int runtimeSeconds = 1000)
        => new()
        {
            ItemId = Guid.NewGuid(),
            Kind = IntroOutroMediaKind.Movie,
            TvdbId = "123",
            TmdbId = tmdbId,
            ImdbId = "tt1234567",
            RuntimeTicks = TimeSpan.FromSeconds(runtimeSeconds).Ticks
        };

    private static IntroOutroLookupRequest EpisodeRequest(
        string? tmdbId,
        string? displayOrder,
        int runtimeSeconds = 1000,
        string? tvdbId = "123")
        => new()
        {
            ItemId = Guid.NewGuid(),
            Kind = IntroOutroMediaKind.Episode,
            TvdbId = tvdbId,
            TmdbId = tmdbId,
            SeasonNumber = 1,
            EpisodeNumber = 2,
            DisplayOrder = displayOrder,
            RuntimeTicks = TimeSpan.FromSeconds(runtimeSeconds).Ticks
        };

    private static TheIntroDbSource CreateIntroDb(RecordingHandler handler)
        => new(
            new IntroOutroHttpTransport(new HttpClient(handler), TimeSpan.Zero, TimeSpan.Zero),
            NullLogger<TheIntroDbSource>.Instance);

    private static TheOtherDbSource CreateOtherDb(RecordingHandler handler)
        => new(
            new IntroOutroHttpTransport(new HttpClient(handler), TimeSpan.Zero, TimeSpan.Zero),
            NullLogger<TheOtherDbSource>.Instance);

    private static IntroDbSource CreateIntroDbApp(RecordingHandler handler)
        => new(
            new IntroOutroHttpTransport(new HttpClient(handler), TimeSpan.Zero, TimeSpan.Zero),
            NullLogger<IntroDbSource>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string body)
        => new(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string?, HttpResponseMessage> _responder;

        public RecordingHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri?.ToString() ?? string.Empty,
                request.RequestUri?.Query ?? string.Empty,
                request.Headers.Authorization?.ToString(),
                body));
            return _responder(request, body);
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        string Uri,
        string Query,
        string? Authorization,
        string? Body);
}
