using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

internal sealed class TheIntroDbSource : IIntroOutroSource, IDisposable
{
    private const string MediaEndpoint = "https://api.theintrodb.org/v4/media";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IntroOutroHttpTransport _transport;
    private readonly ILogger<TheIntroDbSource> _logger;
    private readonly bool _ownsTransport;
    private int _authWarningLogged;

    public TheIntroDbSource(HttpClient httpClient, ILogger<TheIntroDbSource> logger)
        : this(
            new IntroOutroHttpTransport(httpClient, TimeSpan.FromMilliseconds(400)),
            logger,
            ownsTransport: true)
    {
    }

    internal TheIntroDbSource(IntroOutroHttpTransport transport, ILogger<TheIntroDbSource> logger)
        : this(transport, logger, ownsTransport: false)
    {
    }

    private TheIntroDbSource(
        IntroOutroHttpTransport transport,
        ILogger<TheIntroDbSource> logger,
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

    public IntroOutroDataSource Source => IntroOutroDataSource.TheIntroDb;

    public async Task<IntroOutroSourceResult> LookupAsync(
        IntroOutroLookupRequest request,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        if (!TryBuildUri(request, out var uri, out var reason))
        {
            return IntroOutroSourceResult.Inconclusive(reason);
        }

        try
        {
            using var response = await _transport.SendAsync(
                    () => CreateRequest(uri, apiKey),
                    cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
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
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var media = await JsonSerializer
                .DeserializeAsync<TheIntroDbMedia>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            var ranges = new List<IntroOutroRange>();
            AddRanges(ranges, media?.Intro, MediaSegmentType.Intro);
            AddRanges(ranges, media?.Recap, MediaSegmentType.Recap);
            AddRanges(ranges, media?.Credits, MediaSegmentType.Outro);
            AddRanges(ranges, media?.Preview, MediaSegmentType.Preview);
            return IntroOutroSourceResult.Complete(ranges);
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
            _logger.LogDebug(ex, "FastSTRM TheIntroDB request failed for item {ItemId}", request.ItemId);
            return IntroOutroSourceResult.Inconclusive("request failed");
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "FastSTRM TheIntroDB returned invalid JSON for item {ItemId}", request.ItemId);
            return IntroOutroSourceResult.Inconclusive("invalid response");
        }
    }

    private static bool TryBuildUri(
        IntroOutroLookupRequest request,
        out Uri uri,
        out string reason)
    {
        uri = null!;
        reason = string.Empty;
        var hasTvdb = TryGetNumeric(request.TvdbId, out var tvdbId);
        var hasTmdb = TryGetNumeric(request.TmdbId, out var tmdbId);
        var hasImdb = !string.IsNullOrWhiteSpace(request.ImdbId);
        var seasonNumber = request.SeasonNumber;
        var episodeNumber = request.EpisodeNumber;
        if (!hasTvdb && !hasTmdb && !hasImdb)
        {
            reason = "no identifier usable by TheIntroDB";
            return false;
        }

        string? mapping = null;
        var useTvdbForOrder = false;
        if (request.Kind == IntroOutroMediaKind.Episode)
        {
            if (seasonNumber is null || episodeNumber is null)
            {
                reason = "missing season or episode number";
                return false;
            }

            if (!TryNormalizeDisplayOrder(request.DisplayOrder, out mapping, out var isDefaultOrder))
            {
                reason = "unsupported series display order";
                return false;
            }

            if (!isDefaultOrder && !hasTvdb)
            {
                reason = "non-default display order requires a TVDB identifier";
                return false;
            }




            useTvdbForOrder = !isDefaultOrder;
        }

        var query = new List<string>();
        if (useTvdbForOrder)
        {
            query.Add("tvdb_id=" + tvdbId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else if (hasTmdb)
        {
            query.Add("tmdb_id=" + tmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else if (hasTvdb)
        {
            query.Add("tvdb_id=" + tvdbId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            query.Add("imdb_id=" + Uri.EscapeDataString(request.ImdbId!.Trim()));
        }

        if (request.Kind == IntroOutroMediaKind.Episode)
        {
            query.Add("season=" + seasonNumber!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            query.Add("episode=" + episodeNumber!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (useTvdbForOrder && !string.IsNullOrEmpty(mapping))
            {
                query.Add("mapping=" + Uri.EscapeDataString(mapping));
            }
        }

        if (request.RuntimeTicks > 0)
        {
            var durationMs = Math.Max(1, request.RuntimeTicks / TimeSpan.TicksPerMillisecond);
            query.Add("duration_ms=" + durationMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        uri = new Uri(MediaEndpoint + "?" + string.Join("&", query), UriKind.Absolute);
        return true;
    }

    private static bool TryNormalizeDisplayOrder(
        string? displayOrder,
        out string? mapping,
        out bool isDefault)
    {
        var normalized = (displayOrder ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0 || normalized is "default" or "aired" or "airdate")
        {
            mapping = null;
            isDefault = true;
            return true;
        }

        if (normalized is "official" or "dvd" or "absolute" or "alternate" or "regional" or "altdvd" or "alttwo")
        {
            mapping = normalized;
            isDefault = false;
            return true;
        }

        mapping = null;
        isDefault = false;
        return false;
    }

    private static bool TryGetNumeric(string? value, out long number)
        => long.TryParse(
            value?.Trim(),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out number)
            && number > 0;

    private static HttpRequestMessage CreateRequest(Uri uri, string? apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FastSTRM", GetPluginVersion()));
        if (IntroOutroBearerToken.TryCreate(apiKey, out var token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private static void AddRanges(
        ICollection<IntroOutroRange> ranges,
        IReadOnlyList<TheIntroDbSegment>? segments,
        MediaSegmentType type)
    {
        if (segments is null)
        {
            return;
        }

        foreach (var segment in segments)
        {
            if (segment is null)
            {
                continue;
            }

            if (!TryConvertMilliseconds(segment.StartMs, out var start)
                || !TryConvertMilliseconds(segment.EndMs, out var end))
            {
                continue;
            }

            ranges.Add(new IntroOutroRange(type, start, end));
        }
    }

    private static bool TryConvertMilliseconds(long? milliseconds, out long? ticks)
    {
        if (!milliseconds.HasValue)
        {
            ticks = null;
            return true;
        }

        try
        {
            ticks = checked(milliseconds.Value * TimeSpan.TicksPerMillisecond);
            return true;
        }
        catch (OverflowException)
        {
            ticks = null;
            return false;
        }
    }

    private static string DescribeStatus(HttpStatusCode statusCode)
    {
        var description = "HTTP " + ((int)statusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? description + " (check the TheIntroDB API key)"
            : description;
    }

    private static string GetPluginVersion()
    {
        var version = typeof(TheIntroDbSource).Assembly.GetName().Version;
        return version is null ? "0.0.0" : version.ToString(3);
    }

    private void WarnAuthOnce()
    {
        if (Interlocked.Exchange(ref _authWarningLogged, 1) == 0)
        {
            _logger.LogWarning(
                "FastSTRM TheIntroDB rejected the configured credentials (HTTP 401/403). Check the optional TheIntroDB API key; existing segments are kept.");
        }
    }

    private sealed class TheIntroDbMedia
    {
        [JsonPropertyName("intro")]
        public List<TheIntroDbSegment>? Intro { get; set; }

        [JsonPropertyName("recap")]
        public List<TheIntroDbSegment>? Recap { get; set; }

        [JsonPropertyName("credits")]
        public List<TheIntroDbSegment>? Credits { get; set; }

        [JsonPropertyName("preview")]
        public List<TheIntroDbSegment>? Preview { get; set; }
    }

    private sealed class TheIntroDbSegment
    {
        [JsonPropertyName("start_ms")]
        public long? StartMs { get; set; }

        [JsonPropertyName("end_ms")]
        public long? EndMs { get; set; }
    }
}
