using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Core;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Ratings.Sources;

public sealed record WikidataExternalIds(
    string? AniListId,
    string? RottenTomatoesId,
    string? DoubanId,
    string? AllocineId,
    bool AllocineIsFilm)
{
    public static readonly WikidataExternalIds Empty = new(null, null, null, null, true);

    public bool HasAny =>
        !string.IsNullOrWhiteSpace(AniListId)
        || !string.IsNullOrWhiteSpace(RottenTomatoesId)
        || !string.IsNullOrWhiteSpace(DoubanId)
        || !string.IsNullOrWhiteSpace(AllocineId);
}

public sealed partial class WikidataHelper
{
    private const string Endpoint = "https://query.wikidata.org/sparql?format=json&query=";
    private const int DefaultMaxEntries = 1000;
    private static readonly TimeSpan HitTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan EmptyTtl = TimeSpan.FromHours(6);

    private static readonly Dictionary<string, string> SparqlHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Accept"] = "application/sparql-results+json"
    };

    private readonly RatingsHttp _http;
    private readonly int _maxEntries;
    private readonly ConcurrentDictionary<string, CacheItem> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<WikidataExternalIds>>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private int _trimming;

    private sealed class CacheItem
    {
        public required WikidataExternalIds Value { get; init; }

        public DateTimeOffset ExpiresAt { get; init; }

        public long LastAccessedTicks;
    }

    public WikidataHelper(RatingsHttp http, int maxEntries = DefaultMaxEntries)
    {
        _http = http;
        _maxEntries = Math.Max(32, maxEntries);
    }

    public int Count => _cache.Count;

    public async Task<WikidataExternalIds> ResolveAllAsync(
        string imdbId,
        RatingsConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imdbId))
        {
            return WikidataExternalIds.Empty;
        }

        var normalized = imdbId.Trim();
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(normalized, out var cached) && cached.ExpiresAt > now)
        {
            Volatile.Write(ref cached.LastAccessedTicks, now.UtcTicks);
            return cached.Value;
        }

        Lazy<Task<WikidataExternalIds>>? created = null;
        var lazy = _inFlight.GetOrAdd(
            normalized,
            key =>
            {
                created = new Lazy<Task<WikidataExternalIds>>(
                    () => FetchAndReleaseAsync(key, config, logger, created!),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                return created;
            });

        return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PrefetchAsync(
        string imdbId,
        RatingsConfiguration config,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            await ResolveAllAsync(imdbId, config, logger, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[Ratings] Wikidata 预取失败: {ImdbId}", imdbId);
        }
    }

    public async Task<string?> GetAniListIdAsync(string imdbId, RatingsConfiguration config, ILogger logger, CancellationToken ct)
        => (await ResolveAllAsync(imdbId, config, logger, ct).ConfigureAwait(false)).AniListId;

    public async Task<string?> GetRottenTomatoesIdAsync(string imdbId, RatingsConfiguration config, ILogger logger, CancellationToken ct)
        => (await ResolveAllAsync(imdbId, config, logger, ct).ConfigureAwait(false)).RottenTomatoesId;

    public async Task<string?> GetDoubanIdAsync(string imdbId, RatingsConfiguration config, ILogger logger, CancellationToken ct)
        => (await ResolveAllAsync(imdbId, config, logger, ct).ConfigureAwait(false)).DoubanId;

    public async Task<(string? Id, bool IsFilm)> GetAllocineIdAsync(
        string imdbId,
        RatingsConfiguration config,
        ILogger logger,
        CancellationToken ct)
    {
        var ids = await ResolveAllAsync(imdbId, config, logger, ct).ConfigureAwait(false);
        return (ids.AllocineId, ids.AllocineIsFilm);
    }

    public int Prune()
    {
        var now = DateTimeOffset.UtcNow;
        var removed = 0;
        foreach (var pair in _cache)
        {
            if (pair.Value.ExpiresAt <= now && _cache.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        removed += TrimOverflow();
        return removed;
    }

    public void Clear() => _cache.Clear();

    internal static WikidataExternalIds ParseCombinedResponse(string body, ILogger logger)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("results", out var results)
                || !results.TryGetProperty("bindings", out var bindings)
                || bindings.ValueKind != JsonValueKind.Array
                || bindings.GetArrayLength() == 0)
            {
                return WikidataExternalIds.Empty;
            }

            var row = bindings[0];
            var anilist = ReadBinding(row, "anilist");
            var rtid = ReadBinding(row, "rtid");
            var douban = ReadBinding(row, "douban");
            var film = ReadBinding(row, "film");
            var serie = ReadBinding(row, "serie");

            string? allocineId = null;
            var isFilm = true;
            if (!string.IsNullOrWhiteSpace(film))
            {
                allocineId = StripAllocineId(film);
                isFilm = true;
            }
            else if (!string.IsNullOrWhiteSpace(serie))
            {
                allocineId = StripAllocineId(serie);
                isFilm = false;
            }

            return new WikidataExternalIds(anilist, rtid, douban, allocineId, isFilm);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            logger.LogDebug(ex, "[Ratings] Wikidata 联合 SPARQL 响应解析失败");
            return WikidataExternalIds.Empty;
        }
    }

    private async Task<WikidataExternalIds> FetchAndReleaseAsync(
        string imdbId,
        RatingsConfiguration config,
        ILogger logger,
        Lazy<Task<WikidataExternalIds>> self)
    {
        try
        {
            return await FetchCombinedAsync(imdbId, config, logger).ConfigureAwait(false);
        }
        finally
        {
            ((ICollection<KeyValuePair<string, Lazy<Task<WikidataExternalIds>>>>)_inFlight)
                .Remove(new KeyValuePair<string, Lazy<Task<WikidataExternalIds>>>(imdbId, self));
        }
    }

    private async Task<WikidataExternalIds> FetchCombinedAsync(
        string imdbId,
        RatingsConfiguration config,
        ILogger logger)
    {
        var sparql =
            $@"SELECT ?anilist ?rtid ?douban ?film ?serie WHERE {{ ?item wdt:P345 ""{Escape(imdbId)}"" . "
            + "OPTIONAL { ?item wdt:P8729 ?anilist . } "
            + "OPTIONAL { ?item wdt:P1258 ?rtid . } "
            + "OPTIONAL { ?item wdt:P4529 ?douban . } "
            + "OPTIONAL { ?item wdt:P1265 ?film . } "
            + "OPTIONAL { ?item wdt:P1267 ?serie . } } LIMIT 1";

        var url = Endpoint + Uri.EscapeDataString(sparql);
        var result = await _http.GetAsync(
            url,
            config,
            logger,
            SparqlHeaders,
            CancellationToken.None).ConfigureAwait(false);

        if (!result.Ok)
        {
            return WikidataExternalIds.Empty;
        }

        var parsed = ParseCombinedResponse(result.Body, logger);
        var now = DateTimeOffset.UtcNow;
        _cache[imdbId] = new CacheItem
        {
            Value = parsed,
            ExpiresAt = now + (parsed.HasAny ? HitTtl : EmptyTtl),
            LastAccessedTicks = now.UtcTicks
        };

        if (_cache.Count > _maxEntries)
        {
            TrimOverflow();
        }

        return parsed;
    }

    private int TrimOverflow()
    {
        if (_cache.Count <= _maxEntries)
        {
            return 0;
        }

        if (Interlocked.CompareExchange(ref _trimming, 1, 0) != 0)
        {
            return 0;
        }

        try
        {
            var target = Math.Max(1, (int)(_maxEntries * 0.9));
            var overflow = _cache.Count - target;
            if (overflow <= 0)
            {
                return 0;
            }

            var removed = 0;
            foreach (var item in _cache
                .Select(pair => (pair.Key, LastTicks: Volatile.Read(ref pair.Value.LastAccessedTicks)))
                .OrderBy(pair => pair.LastTicks)
                .Take(overflow)
                .ToArray())
            {
                if (_cache.TryRemove(item.Key, out _))
                {
                    removed++;
                }
            }

            return removed;
        }
        finally
        {
            Volatile.Write(ref _trimming, 0);
        }
    }

    private static string? ReadBinding(JsonElement row, string name)
    {
        if (row.TryGetProperty(name, out var prop)
            && prop.TryGetProperty("value", out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        return null;
    }

    private static string Escape(string raw) => raw.Replace("\"", string.Empty, StringComparison.Ordinal);

    private static string? StripAllocineId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var match = AllocineIdRegex().Match(raw);
        if (match.Success)
        {
            return match.Groups[1].Value;
        }

        var digits = new string(Array.FindAll(raw.ToCharArray(), char.IsDigit));
        return digits.Length > 0 ? digits : null;
    }

    [GeneratedRegex(@"=(\d+)", RegexOptions.Compiled)]
    private static partial Regex AllocineIdRegex();
}
