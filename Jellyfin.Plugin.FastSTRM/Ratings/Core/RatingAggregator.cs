using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Models;
using FastSTRM.Ratings.Sources;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Ratings.Core;

public sealed class RatingAggregator : IDisposable
{
    private const int PartialCacheMinutes = 1;
    private const int NegativeCacheMinutes = 3;
    private const int MaxBackgroundRevalidations = 4;
    private const int MaxPendingRevalidations = 16;

    private readonly RatingsHttp _http;
    private readonly RatingCache _cache;
    private readonly SourceHealth _health;
    private readonly SourceRegistry _registry;
    private readonly WikidataHelper _wikidata;
    private readonly ILogger<RatingAggregator> _logger;
    private readonly ConcurrentDictionary<string, Lazy<Task<RatingsResponse>>> _inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _backgroundGate = new(MaxBackgroundRevalidations, MaxBackgroundRevalidations);
    private readonly CancellationTokenSource _shutdownCts = new();
    private int _pendingRevalidations;
    private int _disposed;

    public RatingAggregator(
        RatingsHttp http,
        RatingCache cache,
        SourceHealth health,
        ILogger<RatingAggregator> logger)
        : this(http, cache, health, logger, new WikidataHelper(http), new SourceRegistry())
    {
    }

    public RatingAggregator(
        RatingsHttp http,
        RatingCache cache,
        SourceHealth health,
        WikidataHelper wikidata,
        ILogger<RatingAggregator> logger)
        : this(http, cache, health, logger, wikidata, new SourceRegistry())
    {
    }

    internal RatingAggregator(
        RatingsHttp http,
        RatingCache cache,
        SourceHealth health,
        ILogger<RatingAggregator> logger,
        WikidataHelper wikidata,
        SourceRegistry registry)
    {
        _http = http;
        _cache = cache;
        _health = health;
        _wikidata = wikidata;
        _registry = registry;
        _logger = logger;
    }

    public SourceHealth Health => _health;

    public RatingCache Cache => _cache;

    public WikidataHelper Wikidata => _wikidata;

    public int InFlightCount => _inFlight.Count;

    public async Task<RatingsResponse> GetAsync(RatingQuery query, RatingsConfiguration config, CancellationToken cancellationToken)
    {
        var workQuery = query.Clone();
        workQuery.TmdbId = RatingQuery.SanitizeId(workQuery.TmdbId);
        workQuery.ImdbId = RatingQuery.SanitizeId(workQuery.ImdbId);

        await _cache.EnsureLoadedAsync(TimeSpan.FromMilliseconds(300), cancellationToken).ConfigureAwait(false);

        if (!workQuery.HasAnyId)
        {
            return new RatingsResponse
            {
                ItemId = workQuery.ItemId,
                MediaType = workQuery.MediaType,
                Title = workQuery.Title,
                Message = "该条目没有 TMDb / IMDb Provider ID，无法获取外部评分"
            };
        }

        var key = workQuery.CacheKey();
        var fingerprint = config.ComputeSourcesFingerprint();

        if (_cache.TryGet(key, fingerprint, out var cached) && cached is not null)
        {
            var copy = Clone(cached, fromCache: true);
            copy.ItemId ??= workQuery.ItemId;
            return copy;
        }

        if (_cache.TryGetStale(key, fingerprint, out var stale, out var fetchedAt) && stale is not null)
        {
            var ageMinutes = (int)(DateTimeOffset.UtcNow - fetchedAt).TotalMinutes;
            _logger.LogDebug("[Ratings] 命中过期缓存（{Age} 分钟前），后台刷新: {Key}", ageMinutes, key);
            if (!_inFlight.ContainsKey(key) && Volatile.Read(ref _disposed) == 0)
            {
                _ = RevalidateAsync(workQuery, config, key, fingerprint);
            }

            var copy = Clone(stale, fromCache: true);
            copy.ItemId ??= workQuery.ItemId;
            return copy;
        }

        _cache.RecordMiss();

        var fresh = await AwaitSharedAsync(workQuery, config, key, fingerprint).WaitAsync(cancellationToken).ConfigureAwait(false);
        return Clone(fresh, fromCache: false);
    }

    private Task<RatingsResponse> AwaitSharedAsync(
        RatingQuery query,
        RatingsConfiguration config,
        string key,
        string fingerprint)
    {
        Lazy<Task<RatingsResponse>>? created = null;
        var lazy = _inFlight.GetOrAdd(
            key,
            _ =>
            {
                created = new Lazy<Task<RatingsResponse>>(
                    () => RunBuildAndReleaseAsync(query, config, key, fingerprint, created!),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                return created;
            });

        return lazy.Value;
    }

    private async Task<RatingsResponse> RunBuildAndReleaseAsync(
        RatingQuery query,
        RatingsConfiguration config,
        string key,
        string fingerprint,
        Lazy<Task<RatingsResponse>> self)
    {
        try
        {
            return await BuildAsync(query, config, key, fingerprint, _shutdownCts.Token).ConfigureAwait(false);
        }
        finally
        {
            ReleaseInFlight(key, self);
        }
    }

    private async Task RevalidateAsync(RatingQuery query, RatingsConfiguration config, string key, string fingerprint)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.Increment(ref _pendingRevalidations) > MaxPendingRevalidations)
        {
            Interlocked.Decrement(ref _pendingRevalidations);
            _logger.LogDebug("[Ratings] 后台刷新队列已满，跳过此次刷新: {Key}", key);
            return;
        }

        var acquired = false;
        try
        {
            await _backgroundGate.WaitAsync(_shutdownCts.Token).ConfigureAwait(false);
            acquired = true;
            await AwaitSharedAsync(query, config, key, fingerprint).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Ratings] 后台刷新失败: {Key}", key);
        }
        finally
        {
            if (acquired)
            {
                _backgroundGate.Release();
            }

            Interlocked.Decrement(ref _pendingRevalidations);
        }
    }

    private void ReleaseInFlight(string key, Lazy<Task<RatingsResponse>> lazy)
    {
        ((ICollection<KeyValuePair<string, Lazy<Task<RatingsResponse>>>>)_inFlight)
            .Remove(new KeyValuePair<string, Lazy<Task<RatingsResponse>>>(key, lazy));
    }

    private async Task<RatingsResponse> BuildAsync(
        RatingQuery inputQuery,
        RatingsConfiguration config,
        string cacheKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var query = inputQuery.Clone();
        var stopwatch = Stopwatch.StartNew();
        var context = new SourceContext
        {
            Config = config,
            Http = _http,
            Logger = _logger,
            Wikidata = _wikidata
        };

        var response = new RatingsResponse
        {
            ItemId = query.ItemId,
            MediaType = query.MediaType,
            TmdbId = query.TmdbId,
            ImdbId = query.ImdbId,
            Title = query.Title,
            Year = query.Year,
            Season = query.Season,
            Episode = query.Episode
        };

        try
        {
            var episodeOnly = (query.IsEpisode || query.IsSeason) && config.EnableEpisodeRatings;
            var enabledEnrichment = episodeOnly
                ? Array.Empty<IRatingSource>()
                : _registry.All
                    .Where(source => source.Key is not ("tmdb" or "mdblist"))
                    .Where(source => source.IsEnabled(config))
                    .ToArray();

            var needsImdbId = enabledEnrichment.Any(source =>
                source.Key is "anilist" or "douban" or "allocine" or "certifications");

            Task<string?>? imdbTask = null;
            if (needsImdbId
                && string.IsNullOrWhiteSpace(query.ImdbId)
                && config.EnableTmdb
                && !string.IsNullOrWhiteSpace(query.TmdbId))
            {
                imdbTask = ResolveImdbIdAsync(query, context, cancellationToken);
            }

            Task<SourceResult>? mainTask = null;
            if (_registry.MdbList.IsEnabled(config))
            {
                mainTask = RunAsync(_registry.MdbList, query, context, cancellationToken);
            }
            else
            {
                response.Errors.Add("mdblist: 已在配置中禁用");
            }

            Task<SourceResult>? episodeTask = episodeOnly && config.EnableTmdb
                ? RunAsync(_registry.Tmdb, query, context, cancellationToken)
                : null;

            var earlyEnrichment = new List<Task<SourceResult>>();
            var earlyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!episodeOnly && !string.IsNullOrWhiteSpace(query.ImdbId) && enabledEnrichment.Length > 0)
            {
                foreach (var source in enabledEnrichment)
                {
                    if (source.Key is "allocine" or "certifications")
                    {
                        earlyKeys.Add(source.Key);
                        earlyEnrichment.Add(RunAsync(source, query, context, cancellationToken));
                    }
                }

                if (earlyKeys.Count == 0 && enabledEnrichment.Any(source => source.Key is "anilist"))
                {
                    _ = _wikidata.PrefetchAsync(query.ImdbId!, config, _logger, cancellationToken);
                }
            }

            if (mainTask is not null)
            {
                var main = await mainTask.ConfigureAwait(false);
                MergeResult(response, main, config);

                if (!string.IsNullOrWhiteSpace(main.Title))
                {
                    query.Title = main.Title;
                    response.Title ??= main.Title;
                }

                if (main.Year is > 0)
                {
                    query.Year ??= main.Year;
                    response.Year ??= main.Year;
                }
            }

            if (episodeOnly)
            {
                if (episodeTask is not null)
                {
                    MergeResult(response, await episodeTask.ConfigureAwait(false), config);
                }

                StripShowLevelRatings(response);

                if (response.Ratings.Count > 0)
                {
                    return Finish(response, config, cacheKey, fingerprint, stopwatch, persist: true);
                }
            }

            if (imdbTask is not null)
            {
                var imdb = await imdbTask.ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(imdb))
                {
                    query.ImdbId = imdb;
                    response.ImdbId = imdb;
                }
            }

            var enrichmentList = new List<Task<SourceResult>>(earlyEnrichment);
            foreach (var source in enabledEnrichment)
            {
                if (!earlyKeys.Contains(source.Key))
                {
                    enrichmentList.Add(RunAsync(source, query, context, cancellationToken));
                }
            }

            var enrichment = enrichmentList.ToArray();

            if (enrichment.Length > 0)
            {
                var all = Task.WhenAll(enrichment);
                var grace = Math.Clamp(config.EnrichmentGraceMs, 0, 15000);

                if (grace > 0)
                {
                    using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var delayTask = Task.Delay(grace, graceCts.Token);
                    var first = await Task.WhenAny(all, delayTask).ConfigureAwait(false);
                    graceCts.Cancel();

                    if (!ReferenceEquals(first, all))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var baseSnapshot = Clone(response, fromCache: false);
                        var partial = Clone(response, fromCache: false);
                        partial.Partial = true;
                        foreach (var task in enrichment)
                        {
                            if (task.IsCompletedSuccessfully)
                            {
                                MergeResult(partial, task.Result, config);
                            }
                        }

                        CacheWhenComplete(all, baseSnapshot, config, cacheKey, fingerprint, stopwatch);

                        var finished = Finish(partial, config, cacheKey, fingerprint, stopwatch, persist: false, partial: true);
                        if (config.CacheMinutes > 0 && finished.Ratings.Count > 0)
                        {
                            _cache.Set(
                                cacheKey,
                                finished,
                                Math.Min(config.CacheMinutes, PartialCacheMinutes),
                                fingerprint,
                                persistToDisk: false);
                        }

                        return finished;
                    }
                }

                foreach (var result in await all.ConfigureAwait(false))
                {
                    MergeResult(response, result, config);
                }
            }

            if (response.Ratings.Count == 0 && response.Message is null)
            {
                response.Message = string.IsNullOrWhiteSpace(config.MdbListApiKey) && config.EnableMdbList
                    ? "未配置 MDBList API Key，无法获取多来源评分"
                    : "未获取到评分数据";
            }

            return Finish(response, config, cacheKey, fingerprint, stopwatch, persist: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("[Ratings] 请求被取消: {Key}", query.CacheKey());
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Ratings] 聚合评分失败: {Key}", query.CacheKey());
            response.Errors.Add("internal: " + ex.Message);
            return response;
        }
    }

    private async Task<string?> ResolveImdbIdAsync(RatingQuery query, SourceContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await _registry.ResolveImdbIdAsync(query, context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Ratings] 解析 IMDb ID 失败: {TmdbId}", query.TmdbId);
            return null;
        }
    }

    private void CacheWhenComplete(
        Task<SourceResult[]> all,
        RatingsResponse baseSnapshot,
        RatingsConfiguration config,
        string cacheKey,
        string fingerprint,
        Stopwatch stopwatch)
    {
        _ = all.ContinueWith(
            completed =>
            {
                try
                {
                    if (Volatile.Read(ref _disposed) != 0 || completed.Status != TaskStatus.RanToCompletion)
                    {
                        return;
                    }

                    var snapshot = Clone(baseSnapshot, fromCache: false);
                    snapshot.Partial = null;
                    snapshot.FetchedAt = DateTimeOffset.UtcNow;
                    foreach (var result in completed.Result)
                    {
                        MergeResult(snapshot, result, config);
                    }

                    Finish(snapshot, config, cacheKey, fingerprint, stopwatch, persist: true);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[Ratings] 后台回填缓存失败: {Key}", cacheKey);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public static void StripShowLevelRatings(RatingsResponse response)
    {
        response.Ratings.RemoveAll(entry =>
            string.Equals(entry.Logo, Logos.Tmdb, StringComparison.Ordinal)
            && string.Equals(entry.Scope, "show", StringComparison.Ordinal));
    }

    private RatingsResponse Finish(
        RatingsResponse response,
        RatingsConfiguration config,
        string cacheKey,
        string fingerprint,
        Stopwatch stopwatch,
        bool persist,
        bool partial = false)
    {
        response.Ratings = response.Ratings
            .GroupBy(entry => entry.Source, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(entry => entry.Order)
            .ThenByDescending(entry => entry.Value)
            .Take(Math.Clamp(config.MaxRatingsPerItem, 1, 20))
            .ToList();

        if (!config.ExposeErrors)
        {
            response.Errors.Clear();
        }

        if (persist && config.CacheMinutes > 0)
        {
            if (response.Ratings.Count > 0)
            {
                _cache.Set(cacheKey, response, config.CacheMinutes, fingerprint, persistToDisk: true);
            }
            else
            {
                _cache.SetNegative(cacheKey, response, Math.Min(config.CacheMinutes, NegativeCacheMinutes), fingerprint);
            }
        }

        _logger.LogInformation(
            "[Ratings] 聚合完成{Lag} {Title} ({Year}) 来源 {Count} 个，错误 {Errors} 条，耗时 {Elapsed}ms",
            partial ? "（部分，其余在后台继续）" : string.Empty,
            RatingsLogText.Clean(response.Title),
            response.Year?.ToString() ?? "-",
            response.Ratings.Count,
            response.Errors.Count,
            stopwatch.ElapsedMilliseconds);

        return response;
    }

    private static RatingsResponse Clone(RatingsResponse source, bool fromCache) => new()
    {
        ItemId = source.ItemId,
        MediaType = source.MediaType,
        TmdbId = source.TmdbId,
        ImdbId = source.ImdbId,
        Title = source.Title,
        Year = source.Year,
        Season = source.Season,
        Episode = source.Episode,
        Ratings = new List<RatingEntry>(source.Ratings),
        Badges = new List<string>(source.Badges),
        FromCache = fromCache,
        Partial = source.Partial,
        Errors = new List<string>(source.Errors),
        Message = source.Message,
        FetchedAt = source.FetchedAt
    };

    private void MergeResult(RatingsResponse target, SourceResult result, RatingsConfiguration config)
    {
        if (result.Ratings.Count > 0)
        {
            target.Ratings.AddRange(result.Ratings);
        }

        if (result.Badges.Count > 0)
        {
            foreach (var badge in result.Badges)
            {
                if (!target.Badges.Contains(badge))
                {
                    target.Badges.Add(badge);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(result.Error) && config.ExposeErrors)
        {
            target.Errors.Add(result.Error!);
        }
    }

    private async Task<SourceResult> RunAsync(
        IRatingSource source,
        RatingQuery query,
        SourceContext context,
        CancellationToken cancellationToken)
    {
        if (!_health.IsAvailable(source.Key))
        {
            _logger.LogDebug("[Ratings] {Source} 处于冷却期，跳过", source.Key);
            return SourceResult.Failed($"{source.Key}: 冷却中");
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await source.FetchAsync(query, context, cancellationToken).ConfigureAwait(false);
            if (result.HttpStatus != 429)
            {
                _health.Report(source.Key, result.Success, context.Config.FailureThreshold, context.Config.CooldownMinutes, _logger);
            }

            _logger.LogDebug(
                "[Ratings] {Source} 完成 {Count} 条，{Elapsed}ms，error={Error}",
                source.Key, result.Ratings.Count, stopwatch.ElapsedMilliseconds, result.Error ?? "-");

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _health.Report(source.Key, false, context.Config.FailureThreshold, context.Config.CooldownMinutes, _logger);
            _logger.LogWarning(ex, "[Ratings] 数据源 {Source} 抛出异常", source.Key);
            return SourceResult.Failed($"{source.Key}: {ex.GetType().Name}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            _shutdownCts.Cancel();
        }
        catch
        {
        }

        _shutdownCts.Dispose();
    }
}
