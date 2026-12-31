using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroSegmentProvider : IMediaSegmentProvider
{
    public const string ProviderName = "FastSTRM Intro/Outro";

    private readonly ILibraryManager _libraryManager;
    private readonly IIntroOutroSettingsProvider _settingsProvider;
    private readonly IntroOutroFetchCoordinator _coordinator;
    private readonly IntroOutroClearContext _clearContext;
    private readonly IntroOutroFetchContext _fetchContext;
    private readonly ILogger<IntroOutroSegmentProvider> _logger;

    public IntroOutroSegmentProvider(
        ILibraryManager libraryManager,
        IIntroOutroSettingsProvider settingsProvider,
        IntroOutroFetchCoordinator coordinator,
        IntroOutroClearContext clearContext,
        IntroOutroFetchContext fetchContext,
        ILogger<IntroOutroSegmentProvider> logger)
    {
        _libraryManager = libraryManager;
        _settingsProvider = settingsProvider;
        _coordinator = coordinator;
        _clearContext = clearContext;
        _fetchContext = fetchContext;
        _logger = logger;
    }

    public string Name => ProviderName;

    public ValueTask<bool> Supports(BaseItem item)
    {
        if (item is not (Movie or Episode))
        {
            return new ValueTask<bool>(false);
        }

        if (_clearContext.Current is not null)
        {
            return new ValueTask<bool>(true);
        }

        var settings = _settingsProvider.GetCurrent();
        if (!settings.Enabled)
        {
            return new ValueTask<bool>(false);
        }

        var targetItem = _fetchContext.Current is { } activeItem && activeItem.Id == item.Id
            ? activeItem
            : item;
        return new ValueTask<bool>(GetSources(targetItem, settings) != IntroOutroSources.None);
    }

    public async Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(
        MediaSegmentGenerationRequest request,
        CancellationToken cancellationToken)
    {
        var clearScope = _clearContext.Current;
        if (clearScope is not null)
        {
            clearScope.RecordExisting(request.ExistingSegments);
            return Array.Empty<MediaSegmentDto>();
        }

        var settings = _settingsProvider.GetCurrent();
        if (!settings.Enabled)
        {
            return request.ExistingSegments;
        }

        if (ShouldSkipLookup(settings, request.ExistingSegments))
        {
            var activeLabel = _fetchContext.Current is { } activeItem && activeItem.Id == request.ItemId
                ? IntroOutroItemLabel.Format(activeItem, _libraryManager)
                : request.ItemId.ToString("N");
            _logger.LogDebug(
                "FastSTRM intro/outro skipped lookup for {ItemLabel} ({ItemId}): existing intro/outro segments are present",
                activeLabel,
                request.ItemId);
            return request.ExistingSegments;
        }

        var item = _libraryManager.GetItemById(request.ItemId);
        if (item is null)
        {
            return request.ExistingSegments;
        }

        var sources = GetSources(item, settings);
        if (sources == IntroOutroSources.None)
        {
            return request.ExistingSegments;
        }

        var itemLabel = IntroOutroItemLabel.Format(item, _libraryManager);
        var lookupRequest = BuildLookupRequest(item, settings.AllowMissingRuntime);
        if (lookupRequest is null)
        {
            _logger.LogDebug(
                "FastSTRM intro/outro skipped {ItemLabel} ({ItemId}): metadata needed for lookup is missing",
                itemLabel,
                request.ItemId);
            return request.ExistingSegments;
        }

        var result = await _coordinator
            .FetchAsync(lookupRequest, sources, settings, cancellationToken)
            .ConfigureAwait(false);
        if (result.Outcome == IntroOutroFetchOutcome.Preserve)
        {
            _logger.LogDebug(
                "FastSTRM intro/outro kept existing segments for {ItemLabel} ({ItemId}): {Reason}",
                itemLabel,
                request.ItemId,
                result.Reason ?? "unknown");
            return request.ExistingSegments;
        }

        if (ShouldPreserveExistingForPartial(result, request.ExistingSegments))
        {
            _logger.LogDebug(
                "FastSTRM intro/outro kept existing segments for {ItemLabel} ({ItemId}): the fallback result without a known runtime is partial",
                itemLabel,
                request.ItemId);
            return request.ExistingSegments;
        }

        if (result.IsPartial && result.Segments.Count > 0)
        {
            _logger.LogInformation(
                "FastSTRM intro/outro wrote partial segments for {ItemLabel} ({ItemId}) because its runtime is unknown; segments without an explicit end were skipped",
                itemLabel,
                request.ItemId);
        }

        if (result.Segments.Count == 0)
        {
            return Array.Empty<MediaSegmentDto>();
        }

        return result.Segments
            .Select(segment => new MediaSegmentDto
            {
                Id = Guid.NewGuid(),
                ItemId = request.ItemId,
                Type = segment.Type,
                StartTicks = segment.StartTicks,
                EndTicks = segment.EndTicks
            })
            .ToArray();
    }

    public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken)
        => Task.CompletedTask;

    internal static bool ShouldSkipLookup(
        IntroOutroSettings settings,
        IReadOnlyList<MediaSegmentDto> existingSegments)
        => settings.SkipExistingSegments
            && existingSegments.Any(segment =>
                segment.Type is MediaSegmentType.Intro or MediaSegmentType.Outro);

    internal static bool ShouldPreserveExistingForPartial(
        IntroOutroFetchResult result,
        IReadOnlyList<MediaSegmentDto> existingSegments)
        => result.IsPartial && existingSegments.Count > 0;

    private IntroOutroSources GetSources(BaseItem item, IntroOutroSettings settings)
    {
        try
        {
            var collectionFolders = _libraryManager.GetCollectionFolders(item);
            return collectionFolders.Count == 0
                ? IntroOutroSources.None
                : settings.GetSources(collectionFolders.Select(folder => folder.Id));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                ex,
                "FastSTRM intro/outro could not resolve libraries for {ItemLabel} ({ItemId})",
                IntroOutroItemLabel.Format(item, _libraryManager),
                item.Id);
            return IntroOutroSources.None;
        }
    }

    private static IntroOutroLookupRequest? BuildLookupRequest(BaseItem item, bool allowMissingRuntime)
        => item switch
        {
            Movie movie => IntroOutroLookupRequestBuilder.FromMovie(movie, allowMissingRuntime),
            Episode episode => IntroOutroLookupRequestBuilder.FromEpisode(
                episode,
                episode.Series,
                allowMissingRuntime),
            _ => null
        };
}
