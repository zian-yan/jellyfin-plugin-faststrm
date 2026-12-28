using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

internal sealed class TheOtherDbSource : IIntroOutroSource, IDisposable
{
    private const string MetadataEndpoint = "https://playback.theotherdb.org/api/metadata";

    private const int PageSize = 30;
    private const int MaximumPages = 10;
    private static readonly string[] Includes =
    [
        "base_video_list",
        "base_video_season",
        "base_video_episode",
        "marker"
    ];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IntroOutroHttpTransport _transport;
    private readonly ILogger<TheOtherDbSource> _logger;
    private readonly bool _ownsTransport;
    private int _authWarningLogged;

    public TheOtherDbSource(HttpClient httpClient, ILogger<TheOtherDbSource> logger)
        : this(
            new IntroOutroHttpTransport(httpClient, TimeSpan.FromMilliseconds(250)),
            logger,
            ownsTransport: true)
    {
    }

    internal TheOtherDbSource(IntroOutroHttpTransport transport, ILogger<TheOtherDbSource> logger)
        : this(transport, logger, ownsTransport: false)
    {
    }

    private TheOtherDbSource(
        IntroOutroHttpTransport transport,
        ILogger<TheOtherDbSource> logger,
        bool ownsTransport)
    {
        _transport = transport;
        _logger = logger;
        _ownsTransport = ownsTransport;
    }

    public void Dispose()
    {
        if (_ownsTransport)
        {
            _transport.Dispose();
        }
    }

    public IntroOutroDataSource Source => IntroOutroDataSource.TheOtherDb;

    public async Task<IntroOutroSourceResult> LookupAsync(
        IntroOutroLookupRequest request,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        if (!TryCreatePayload(request, out var payload, out var reason))
        {
            return IntroOutroSourceResult.Inconclusive(reason);
        }

        var hasRuntime = request.RuntimeTicks > 0;
        var runtimeSeconds = hasRuntime
            ? request.RuntimeTicks / (double)TimeSpan.TicksPerSecond
            : 0;
        var toleranceSeconds = hasRuntime
            ? Math.Max(2.0, runtimeSeconds * 0.005)
            : 0;
        double? bestDelta = null;
        var candidates = new List<TheOtherDbItem>();
        TheOtherDbItem? uniqueVersion = null;
        var matchingVersionCount = 0;

        try
        {
            for (var page = 1; page <= MaximumPages; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                payload.Page = page;
                var body = JsonSerializer.Serialize(payload, JsonOptions);

                using var response = await _transport.SendAsync(
                        () => CreateRequest(body, apiKey),
                        cancellationToken)
                    .ConfigureAwait(false);

                if (page == 1
                    && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
                {
                    Volatile.Write(ref _authWarningLogged, 0);
                    return IntroOutroSourceResult.Complete(Array.Empty<IntroOutroRange>());
                }

                if (!response.IsSuccessStatusCode)
                {
                    var dailyLimitReset = await IntroOutroDailyLimitDetector
                        .TryReadResetAsync(response, cancellationToken)
                        .ConfigureAwait(false);
                    if (dailyLimitReset is { } resetAt)
                    {
                        return IntroOutroSourceResult.DailyLimitReached(resetAt);
                    }

                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        WarnAuthOnce();
                    }

                    return IntroOutroSourceResult.Inconclusive(DescribeStatus(response.StatusCode));
                }

                Volatile.Write(ref _authWarningLogged, 0);
                await using var stream = await response.Content
                    .ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                var pageResult = await JsonSerializer
                    .DeserializeAsync<TheOtherDbPage>(stream, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                if (pageResult is null)
                {
                    return IntroOutroSourceResult.Inconclusive("invalid response");
                }

                if (pageResult.Items is not null)
                {
                    foreach (var item in pageResult.Items)
                    {
                        if (!MatchesRequest(item, request))
                        {
                            continue;
                        }

                        if (!hasRuntime)
                        {
                            matchingVersionCount++;
                            if (matchingVersionCount > 1)
                            {
                                return IntroOutroSourceResult.AmbiguousVersion(
                                    "multiple versions exist and media duration is unknown");
                            }

                            uniqueVersion = item;
                            continue;
                        }

                        if (item.VersionRuntime is null
                            || !double.IsFinite(item.VersionRuntime.Value)
                            || item.VersionRuntime.Value <= 0)
                        {
                            continue;
                        }

                        var delta = Math.Abs(item.VersionRuntime.Value - runtimeSeconds);
                        if (delta > toleranceSeconds)
                        {
                            continue;
                        }

                        if (bestDelta is null || delta < bestDelta.Value - 0.000001)
                        {
                            bestDelta = delta;
                            candidates.Clear();
                            candidates.Add(item);
                        }
                        else if (Math.Abs(delta - bestDelta.Value) <= 0.000001)
                        {
                            candidates.Add(item);
                        }
                    }
                }

                if (!pageResult.HasMore)
                {
                    break;
                }

                if (page == MaximumPages)
                {
                    if (!hasRuntime)
                    {
                        return IntroOutroSourceResult.AmbiguousVersion(
                            "too many versions to inspect safely without a known duration");
                    }

                    return IntroOutroSourceResult.Inconclusive("too many versions to inspect safely");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return IntroOutroSourceResult.Inconclusive("request timed out");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "FastSTRM TheOtherDB request failed for item {ItemId}", request.ItemId);
            return IntroOutroSourceResult.Inconclusive("request failed");
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "FastSTRM TheOtherDB returned invalid JSON for item {ItemId}", request.ItemId);
            return IntroOutroSourceResult.Inconclusive("invalid response");
        }

        if (!hasRuntime)
        {
            return uniqueVersion is null
                ? IntroOutroSourceResult.Complete(Array.Empty<IntroOutroRange>())
                : IntroOutroSourceResult.Complete(CreateRanges(uniqueVersion.Markers));
        }

        if (candidates.Count == 0)
        {
            return IntroOutroSourceResult.Inconclusive("no version matches the item duration");
        }

        var firstSignature = GetMarkerSignature(candidates[0].Markers);
        for (var i = 1; i < candidates.Count; i++)
        {
            if (!string.Equals(firstSignature, GetMarkerSignature(candidates[i].Markers), StringComparison.Ordinal))
            {
                return IntroOutroSourceResult.Inconclusive("multiple equally close versions have different markers");
            }
        }

        return IntroOutroSourceResult.Complete(CreateRanges(candidates[0].Markers));
    }

    private static IReadOnlyList<IntroOutroRange> CreateRanges(
        IReadOnlyList<TheOtherDbMarker>? markers)
    {
        var ranges = new List<IntroOutroRange>();
        foreach (var marker in markers ?? [])
        {
            if (marker is null)
            {
                continue;
            }

            MediaSegmentType? type = marker.MarkerType?.ToLowerInvariant() switch
            {
                "intro" => MediaSegmentType.Intro,
                "recap" => MediaSegmentType.Recap,
                "credits" => MediaSegmentType.Outro,
                "preview" => MediaSegmentType.Preview,
                "advertisement" => MediaSegmentType.Commercial,
                _ => null
            };
            if (type is null)
            {
                continue;
            }

            if (!TryConvertSeconds(marker.TimeStart, out var startTicks)
                || !TryConvertSeconds(marker.TimeEnd, out var endTicks)
                || startTicks is null
                || endTicks is null)
            {
                continue;
            }

            ranges.Add(new IntroOutroRange(type.Value, startTicks, endTicks));
        }

        return ranges;
    }

    private static bool TryCreatePayload(
        IntroOutroLookupRequest request,
        out TheOtherDbRequest payload,
        out string reason)
    {
        payload = null!;
        reason = string.Empty;
        if (!TryGetPositiveNumber(request.TmdbId, out var tmdbId))
        {
            reason = "TheOtherDB requires a TMDB identifier";
            return false;
        }

        if (request.Kind == IntroOutroMediaKind.Episode)
        {
            if (request.SeasonNumber is null || request.EpisodeNumber is null)
            {
                reason = "missing season or episode number";
                return false;
            }

            if (!IsDefaultDisplayOrder(request.DisplayOrder))
            {
                reason = "TheOtherDB only supports the default/aired episode order";
                return false;
            }
        }

        payload = new TheOtherDbRequest
        {
            PlatformType = request.Kind == IntroOutroMediaKind.Movie ? "tmdb_id_movie" : "tmdb_id_tv",
            PlatformValue = tmdbId.ToString(CultureInfo.InvariantCulture),
            SeasonNumber = request.Kind == IntroOutroMediaKind.Episode ? request.SeasonNumber : null,
            EpisodeNumber = request.Kind == IntroOutroMediaKind.Episode ? request.EpisodeNumber : null,
            Includes = Includes,
            Page = 1,
            PageSize = PageSize
        };
        return true;
    }

    private static bool IsDefaultDisplayOrder(string? displayOrder)
    {
        var normalized = (displayOrder ?? string.Empty).Trim().ToLowerInvariant();
        return normalized.Length == 0 || normalized is "default" or "aired" or "airdate";
    }

    private static bool TryGetPositiveNumber(string? value, out long number)
        => long.TryParse(
            value?.Trim(),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out number)
            && number > 0;

    private static bool MatchesRequest(TheOtherDbItem item, IntroOutroLookupRequest request)
    {
        var expectedType = request.Kind == IntroOutroMediaKind.Movie ? "movie" : "tv";
        if (!string.Equals(item.VideoType, expectedType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (request.Kind == IntroOutroMediaKind.Episode)
        {
            if (item.BaseVideoSeason?.SeasonNumber != request.SeasonNumber
                || item.BaseVideoEpisode?.EpisodeNumber != request.EpisodeNumber)
            {
                return false;
            }
        }

        return true;
    }

    private static string GetMarkerSignature(IReadOnlyList<TheOtherDbMarker>? markers)
    {
        if (markers is null || markers.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            "\n",
            markers
                .Where(marker => marker is not null)
                .Select(marker => string.Join(
                    "|",
                    marker.MarkerType?.ToLowerInvariant() ?? string.Empty,
                    marker.TimeStart?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
                    marker.TimeEnd?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty))
                .OrderBy(value => value, StringComparer.Ordinal));
    }

    private static bool TryConvertSeconds(double? seconds, out long? ticks)
    {
        ticks = null;
        if (!seconds.HasValue)
        {
            return true;
        }

        if (!double.IsFinite(seconds.Value))
        {
            return false;
        }

        var value = seconds.Value * TimeSpan.TicksPerSecond;
        if (value > long.MaxValue || value < long.MinValue)
        {
            return false;
        }

        ticks = (long)Math.Round(value, MidpointRounding.AwayFromZero);
        return true;
    }

    private static HttpRequestMessage CreateRequest(string body, string? apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, MetadataEndpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FastSTRM", GetPluginVersion()));
        if (IntroOutroBearerToken.TryCreate(apiKey, out var token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private static string DescribeStatus(HttpStatusCode statusCode)
    {
        var description = "HTTP " + ((int)statusCode).ToString(CultureInfo.InvariantCulture);
        return statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? description + " (check the TheOtherDB API key)"
            : description;
    }

    private static string GetPluginVersion()
    {
        var version = typeof(TheOtherDbSource).Assembly.GetName().Version;
        return version is null ? "0.0.0" : version.ToString(3);
    }

    private void WarnAuthOnce()
    {
        if (Interlocked.Exchange(ref _authWarningLogged, 1) == 0)
        {
            _logger.LogWarning(
                "FastSTRM TheOtherDB rejected the configured credentials (HTTP 401/403). Check the optional TheOtherDB API key; existing segments are kept.");
        }
    }

    private sealed class TheOtherDbRequest
    {
        [JsonPropertyName("platform_type")]
        public string PlatformType { get; set; } = string.Empty;

        [JsonPropertyName("platform_value")]
        public string PlatformValue { get; set; } = string.Empty;

        [JsonPropertyName("season_number")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SeasonNumber { get; set; }

        [JsonPropertyName("episode_number")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EpisodeNumber { get; set; }

        [JsonPropertyName("includes")]
        public IReadOnlyList<string> Includes { get; set; } = Array.Empty<string>();

        [JsonPropertyName("page")]
        public int Page { get; set; }

        [JsonPropertyName("page_size")]
        public int PageSize { get; set; }
    }

    private sealed class TheOtherDbPage
    {
        [JsonPropertyName("has_more")]
        public bool HasMore { get; set; }

        [JsonPropertyName("items")]
        public List<TheOtherDbItem>? Items { get; set; }
    }

    private sealed class TheOtherDbItem
    {
        [JsonPropertyName("video_type")]
        public string? VideoType { get; set; }

        [JsonPropertyName("version_runtime")]
        public double? VersionRuntime { get; set; }

        [JsonPropertyName("base_video_season")]
        public TheOtherDbSeason? BaseVideoSeason { get; set; }

        [JsonPropertyName("base_video_episode")]
        public TheOtherDbEpisode? BaseVideoEpisode { get; set; }

        [JsonPropertyName("marker")]
        public List<TheOtherDbMarker>? Markers { get; set; }
    }

    private sealed class TheOtherDbSeason
    {
        [JsonPropertyName("season_number")]
        public int? SeasonNumber { get; set; }
    }

    private sealed class TheOtherDbEpisode
    {
        [JsonPropertyName("episode_number")]
        public int? EpisodeNumber { get; set; }
    }

    private sealed class TheOtherDbMarker
    {
        [JsonPropertyName("marker_type")]
        public string? MarkerType { get; set; }

        [JsonPropertyName("time_start")]
        public double? TimeStart { get; set; }

        [JsonPropertyName("time_end")]
        public double? TimeEnd { get; set; }
    }
}
