using System;
using FastSTRM.Ratings.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Ratings.Core;

public static class RatingQueryBuilder
{
    public static RatingQuery FromItem(
        BaseItem item,
        ILibraryManager libraryManager,
        ILogger logger,
        int? seasonOverride = null,
        int? episodeOverride = null)
    {
        var mediaType = item is Series or Season or Episode ? "show" : "movie";
        int? season = seasonOverride;
        int? episode = episodeOverride;

        BaseItem providerSource = item;

        if (item is Episode episodeItem)
        {
            season ??= episodeItem.ParentIndexNumber;
            episode ??= episodeItem.IndexNumber;
            providerSource = ResolveSeries(episodeItem.SeriesId, libraryManager, logger) ?? item;
        }
        else if (item is Season seasonItem)
        {
            season ??= seasonItem.IndexNumber;
            providerSource = ResolveSeries(seasonItem.SeriesId, libraryManager, logger) ?? item;
        }

        var tmdbId = RatingQuery.SanitizeId(
            RatingsHostInfo.GetProviderId(providerSource, MetadataProvider.Tmdb)
            ?? RatingsHostInfo.GetProviderId(item, MetadataProvider.Tmdb));
        var imdbId = RatingQuery.SanitizeId(
            RatingsHostInfo.GetProviderId(providerSource, MetadataProvider.Imdb)
            ?? RatingsHostInfo.GetProviderId(item, MetadataProvider.Imdb));

        return new RatingQuery
        {
            ItemId = item.Id,
            MediaType = mediaType,
            TmdbId = tmdbId,
            ImdbId = imdbId,
            Title = item.Name,
            Year = item.ProductionYear,
            Season = mediaType == "show" ? season : null,
            Episode = episode
        };
    }

    private static BaseItem? ResolveSeries(Guid seriesId, ILibraryManager libraryManager, ILogger logger)
    {
        if (seriesId == Guid.Empty)
        {
            return null;
        }

        try
        {
            return libraryManager.GetItemById(seriesId);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[Ratings] 回溯剧集失败 {SeriesId}", seriesId);
            return null;
        }
    }
}
