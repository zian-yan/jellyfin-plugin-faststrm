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
        IntroOutroDataSource.TheOtherDb
    ];

    private readonly IReadOnlyDictionary<IntroOutroDataSource, IIntroOutroSource> _sources;
    private readonly ILogger<IntroOutroFetchCoordinator> _logger;

    public IntroOutroFetchCoordinator(
        IEnumerable<IIntroOutroSource> sources,
        ILogger<IntroOutroFetchCoordinator> logger)
    {
        _sources = sources.ToDictionary(source => source.Source);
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

        return IntroOutroFetchResult.Apply(merged);
    }

    private static bool IsSelected(IntroOutroSources selectedSources, IntroOutroDataSource source)
        => source switch
        {
            IntroOutroDataSource.TheIntroDb => selectedSources.HasFlag(IntroOutroSources.TheIntroDb),
            IntroOutroDataSource.TheOtherDb => selectedSources.HasFlag(IntroOutroSources.TheOtherDb),
            _ => false
        };
}
