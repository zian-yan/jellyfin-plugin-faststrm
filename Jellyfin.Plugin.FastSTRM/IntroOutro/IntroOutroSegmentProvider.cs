using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    private readonly ILogger<IntroOutroSegmentProvider> _logger;

    public IntroOutroSegmentProvider(
        ILibraryManager libraryManager,
        IIntroOutroSettingsProvider settingsProvider,
        IntroOutroFetchCoordinator coordinator,
        IntroOutroClearContext clearContext,
        ILogger<IntroOutroSegmentProvider> logger)
    {
        _libraryManager = libraryManager;
        _settingsProvider = settingsProvider;
        _coordinator = coordinator;
        _clearContext = clearContext;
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

        return new ValueTask<bool>(GetSources(item, settings) != IntroOutroSources.None);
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

        var lookupRequest = BuildLookupRequest(item);
        if (lookupRequest is null)
        {
            _logger.LogDebug(
                "FastSTRM intro/outro skipped item {ItemId}: metadata needed for lookup is missing",
                request.ItemId);
            return request.ExistingSegments;
        }

        var result = await _coordinator
            .FetchAsync(lookupRequest, sources, settings, cancellationToken)
            .ConfigureAwait(false);
        if (result.Outcome == IntroOutroFetchOutcome.Preserve)
        {
            _logger.LogDebug(
                "FastSTRM intro/outro kept existing segments for item {ItemId}: {Reason}",
                request.ItemId,
                result.Reason ?? "unknown");
            return request.ExistingSegments;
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
            _logger.LogDebug(ex, "FastSTRM intro/outro could not resolve libraries for item {ItemId}", item.Id);
            return IntroOutroSources.None;
        }
    }

    private static IntroOutroLookupRequest? BuildLookupRequest(BaseItem item)
        => item switch
        {
            Movie movie => IntroOutroLookupRequestBuilder.FromMovie(movie),
            Episode episode => IntroOutroLookupRequestBuilder.FromEpisode(episode, episode.Series),
            _ => null
        };
}
