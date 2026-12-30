using System;
using System.Collections.Generic;
using System.Globalization;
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

internal sealed class IntroDbSource : IIntroOutroSource, IDisposable
{
    private const string SegmentsEndpoint = "https://api.introdb.app/segments";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IntroOutroHttpTransport _transport;
    private readonly ILogger<IntroDbSource> _logger;
    private readonly bool _ownsTransport;

    public IntroDbSource(HttpClient httpClient, ILogger<IntroDbSource> logger)
        : this(
            new IntroOutroHttpTransport(httpClient, TimeSpan.FromMilliseconds(250)),
            logger,
            ownsTransport: true)
    {
    }

    internal IntroDbSource(IntroOutroHttpTransport transport, ILogger<IntroDbSource> logger)
        : this(transport, logger, ownsTransport: false)
    {
    }

    private IntroDbSource(
        IntroOutroHttpTransport transport,
        ILogger<IntroDbSource> logger,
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

    public IntroOutroDataSource Source => IntroOutroDataSource.IntroDb;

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
                    () => CreateRequest(uri),
                    cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
            {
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

                return IntroOutroSourceResult.Inconclusive(DescribeStatus(response.StatusCode));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var payload = await JsonSerializer
                .DeserializeAsync<IntroDbSegmentsResponse>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            var ranges = new List<IntroOutroRange>();
            AddRange(ranges, payload?.Intro, MediaSegmentType.Intro);
            AddRange(ranges, payload?.Recap, MediaSegmentType.Recap);
            AddRange(ranges, payload?.Outro, MediaSegmentType.Outro);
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
            _logger.LogDebug(ex, "FastSTRM IntroDB request failed for item {ItemId}", request.ItemId);
            return IntroOutroSourceResult.Inconclusive("request failed");
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "FastSTRM IntroDB returned invalid JSON for item {ItemId}", request.ItemId);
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
        if (!TryNormalizeImdbId(request.ImdbId, out var imdbId))
        {
            reason = "IntroDB requires a valid IMDb identifier";
            return false;
        }

        var query = new List<string>
        {
            "imdb_id=" + Uri.EscapeDataString(imdbId)
        };

        if (request.Kind == IntroOutroMediaKind.Episode)
        {
            if (request.SeasonNumber is null || request.EpisodeNumber is null)
            {
                reason = "missing season or episode number";
                return false;
            }

            if (request.SeasonNumber.Value < 1 || request.EpisodeNumber.Value < 1)
            {
                reason = "IntroDB requires positive season and episode numbers";
                return false;
            }

            if (!IsDefaultDisplayOrder(request.DisplayOrder))
            {
                reason = "IntroDB only supports the default/aired episode order";
                return false;
            }

            query.Add("season=" + request.SeasonNumber.Value.ToString(CultureInfo.InvariantCulture));
            query.Add("episode=" + request.EpisodeNumber.Value.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            query.Add("is_movie=true");
        }

        uri = new Uri(SegmentsEndpoint + "?" + string.Join("&", query), UriKind.Absolute);
        return true;
    }

    private static bool TryNormalizeImdbId(string? value, out string imdbId)
    {
        imdbId = string.Empty;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 9)
        {
            return false;
        }

        if ((trimmed[0] != 't' && trimmed[0] != 'T')
            || (trimmed[1] != 't' && trimmed[1] != 'T'))
        {
            return false;
        }

        for (var index = 2; index < trimmed.Length; index++)
        {
            if (!char.IsAsciiDigit(trimmed[index]))
            {
                return false;
            }
        }

        imdbId = "tt" + trimmed[2..];
        return true;
    }

    private static bool IsDefaultDisplayOrder(string? displayOrder)
    {
        var normalized = (displayOrder ?? string.Empty).Trim().ToLowerInvariant();
        return normalized.Length == 0 || normalized is "default" or "aired" or "airdate";
    }

    private static HttpRequestMessage CreateRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FastSTRM", GetPluginVersion()));
        return request;
    }

    private static void AddRange(
        ICollection<IntroOutroRange> ranges,
        IntroDbSegment? segment,
        MediaSegmentType type)
    {
        if (segment is null)
        {
            return;
        }

        if (!TryConvertTimestamp(segment.StartMs, segment.StartSec, out var startTicks)
            || !TryConvertTimestamp(segment.EndMs, segment.EndSec, out var endTicks)
            || startTicks is null
            || endTicks is null)
        {
            return;
        }

        ranges.Add(new IntroOutroRange(type, startTicks, endTicks));
    }

    private static bool TryConvertTimestamp(long? milliseconds, double? seconds, out long? ticks)
    {
        if (milliseconds.HasValue)
        {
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

        if (!seconds.HasValue)
        {
            ticks = null;
            return true;
        }

        if (!double.IsFinite(seconds.Value))
        {
            ticks = null;
            return false;
        }

        var value = seconds.Value * TimeSpan.TicksPerSecond;
        if (value > long.MaxValue || value < long.MinValue)
        {
            ticks = null;
            return false;
        }

        ticks = (long)Math.Round(value, MidpointRounding.AwayFromZero);
        return true;
    }

    private static string DescribeStatus(HttpStatusCode statusCode)
        => "HTTP " + ((int)statusCode).ToString(CultureInfo.InvariantCulture);

    private static string GetPluginVersion()
    {
        var version = typeof(IntroDbSource).Assembly.GetName().Version;
        return version is null ? "0.0.0" : version.ToString(3);
    }

    private sealed class IntroDbSegmentsResponse
    {
        [JsonPropertyName("intro")]
        public IntroDbSegment? Intro { get; set; }

        [JsonPropertyName("recap")]
        public IntroDbSegment? Recap { get; set; }

        [JsonPropertyName("outro")]
        public IntroDbSegment? Outro { get; set; }
    }

    private sealed class IntroDbSegment
    {
        [JsonPropertyName("start_ms")]
        public long? StartMs { get; set; }

        [JsonPropertyName("end_ms")]
        public long? EndMs { get; set; }

        [JsonPropertyName("start_sec")]
        public double? StartSec { get; set; }

        [JsonPropertyName("end_sec")]
        public double? EndSec { get; set; }
    }
}
