using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroFetchCoordinator
{
    private static readonly IntroOutroDataSource[] SourceOrder =
    [
        IntroOutroDataSource.TheIntroDb,
        IntroOutroDataSource.TheOtherDb,
        IntroOutroDataSource.IntroDb
    ];

    private readonly IReadOnlyDictionary<IntroOutroDataSource, IIntroOutroSource> _sources;
    private readonly IntroOutroSourceQuota _quota;
    private readonly ILogger<IntroOutroFetchCoordinator> _logger;

    public IntroOutroFetchCoordinator(
        IEnumerable<IIntroOutroSource> sources,
        IntroOutroSourceQuota quota,
        ILogger<IntroOutroFetchCoordinator> logger)
    {
        _sources = sources.ToDictionary(source => source.Source);
        _quota = quota;
        _logger = logger;
    }

    public async Task<IntroOutroFetchResult> FetchAsync(
        IntroOutroLookupRequest request,
        IntroOutroSources selectedSources,
        IntroOutroSettings settings,
        CancellationToken cancellationToken)
    {
        if (selectedSources == IntroOutroSources.None)
        {
            return IntroOutroFetchResult.Preserve("no enabled data source");
        }

        if ((selectedSources & _quota.GetReachedSources()) != IntroOutroSources.None)
        {
            return IntroOutroFetchResult.Preserve("a required data source reached its daily limit");
        }

        if (request.RuntimeTicks <= 0)
        {
            if (!settings.AllowMissingRuntime)
            {
                return IntroOutroFetchResult.Preserve("item duration is unknown");
            }

            return await FetchPartialAsync(request, selectedSources, settings, cancellationToken)
                .ConfigureAwait(false);
        }

        var results = new Dictionary<IntroOutroDataSource, IReadOnlyDictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>>>();
        foreach (var sourceId in SourceOrder)
        {
            if (!IsSelected(selectedSources, sourceId))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!_sources.TryGetValue(sourceId, out var source))
            {
                return IntroOutroFetchResult.Preserve($"{sourceId} is not registered");
            }

            IntroOutroSourceResult sourceResult;
            try
            {
                sourceResult = await source.LookupAsync(request, settings.GetApiKey(sourceId), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(
                    ex,
                    "FastSTRM intro/outro lookup failed for item {ItemId} at {Source}",
                    request.ItemId,
                    sourceId);
                return IntroOutroFetchResult.Preserve($"{sourceId} failed");
            }

            if (sourceResult.Outcome == IntroOutroSourceOutcome.DailyLimitReached)
            {
                var resetAt = sourceResult.ResetAt ?? DateTimeOffset.UtcNow.AddHours(1);
                if (_quota.MarkReached(sourceId, resetAt))
                {
                    _logger.LogWarning(
                        "FastSTRM {Source} daily limit reached; skipping requests to it until {ResetAt:O}",
                        sourceId,
                        resetAt);
                }

                return IntroOutroFetchResult.Preserve($"{sourceId} daily limit reached");
            }

            if (sourceResult.Outcome != IntroOutroSourceOutcome.Complete)
            {
                _logger.LogDebug(
                    "FastSTRM intro/outro lookup was inconclusive for item {ItemId} at {Source}: {Reason}",
                    request.ItemId,
                    sourceId,
                    sourceResult.Reason ?? "unknown");
                return IntroOutroFetchResult.Preserve(
                    $"{sourceId} inconclusive: {sourceResult.Reason ?? "unknown"}");
            }

            results[sourceId] = IntroOutroSegmentNormalizer.ByType(sourceResult.Ranges, request.RuntimeTicks);
        }

        return IntroOutroFetchResult.Apply(MergeByType(results));
    }

    private async Task<IntroOutroFetchResult> FetchPartialAsync(
        IntroOutroLookupRequest request,
        IntroOutroSources selectedSources,
        IntroOutroSettings settings,
        CancellationToken cancellationToken)
    {
        var results = new Dictionary<IntroOutroDataSource, IReadOnlyDictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>>>();
        var isPartial = false;
        foreach (var sourceId in SourceOrder)
        {
            if (!IsSelected(selectedSources, sourceId))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!_sources.TryGetValue(sourceId, out var source))
            {
                isPartial = true;
                _logger.LogDebug(
                    "FastSTRM intro/outro partial lookup skipped item {ItemId}: {Source} is not registered",
                    request.ItemId,
                    sourceId);
                continue;
            }

            IntroOutroSourceResult sourceResult;
            try
            {
                sourceResult = await source.LookupAsync(request, settings.GetApiKey(sourceId), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                isPartial = true;
                _logger.LogDebug(
                    ex,
                    "FastSTRM intro/outro partial lookup failed for item {ItemId} at {Source}",
                    request.ItemId,
                    sourceId);
                continue;
            }

            if (sourceResult.Outcome == IntroOutroSourceOutcome.DailyLimitReached)
            {
                var resetAt = sourceResult.ResetAt ?? DateTimeOffset.UtcNow.AddHours(1);
                if (_quota.MarkReached(sourceId, resetAt))
                {
                    _logger.LogWarning(
                        "FastSTRM {Source} daily limit reached; skipping requests to it until {ResetAt:O}",
                        sourceId,
                        resetAt);
                }

                return IntroOutroFetchResult.Preserve($"{sourceId} daily limit reached");
            }

            if (sourceResult.Outcome != IntroOutroSourceOutcome.Complete)
            {
                isPartial = true;
                _logger.LogDebug(
                    "FastSTRM intro/outro partial lookup skipped {Source} for item {ItemId}: {Reason}",
                    sourceId,
                    request.ItemId,
                    sourceResult.Reason ?? "unknown");
                continue;
            }

            if (HasUnresolvedRanges(sourceResult.Ranges))
            {
                isPartial = true;
            }

            results[sourceId] = IntroOutroSegmentNormalizer.ByTypeWithoutRuntime(sourceResult.Ranges);
        }

        return IntroOutroFetchResult.Apply(MergeByType(results), isPartial);
    }

    private static bool HasUnresolvedRanges(IReadOnlyList<IntroOutroRange> ranges)
    {
        foreach (var range in ranges)
        {
            if (!IntroOutroSegmentNormalizer.IsSupported(range.Type))
            {
                continue;
            }

            if (range.EndTicks is not { } end)
            {
                return true;
            }

            var start = range.StartTicks ?? 0;
            if (start < 0)
            {
                start = 0;
            }

            if (end <= start)
            {
                return true;
            }
        }

        return false;
    }

    private static List<IntroOutroSegment> MergeByType(
        IReadOnlyDictionary<IntroOutroDataSource, IReadOnlyDictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>>> results)
    {
        var merged = new List<IntroOutroSegment>();
        foreach (var type in IntroOutroSegmentNormalizer.SupportedTypes)
        {
            foreach (var sourceId in SourceOrder)
            {
                if (results.TryGetValue(sourceId, out var byType)
                    && byType.TryGetValue(type, out var sourceSegments)
                    && sourceSegments.Count > 0)
                {
                    merged.AddRange(sourceSegments);
                    break;
                }
            }
        }

        merged.Sort((left, right) =>
        {
            var start = left.StartTicks.CompareTo(right.StartTicks);
            return start != 0 ? start : left.Type.CompareTo(right.Type);
        });
        return merged;
    }

    private static bool IsSelected(IntroOutroSources selectedSources, IntroOutroDataSource source)
        => source switch
        {
            IntroOutroDataSource.TheIntroDb => selectedSources.HasFlag(IntroOutroSources.TheIntroDb),
            IntroOutroDataSource.TheOtherDb => selectedSources.HasFlag(IntroOutroSources.TheOtherDb),
            IntroOutroDataSource.IntroDb => selectedSources.HasFlag(IntroOutroSources.IntroDb),
            _ => false
        };
}
