using System;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace FastSTRM.IntroOutro;

internal static class IntroOutroLookupRequestBuilder
{
    public static IntroOutroLookupRequest? FromMovie(Movie movie, bool allowMissingRuntime = false)
    {
        var runtime = movie.RunTimeTicks ?? 0;
        if (runtime <= 0 && !allowMissingRuntime)
        {
            return null;
        }

        return new IntroOutroLookupRequest
        {
            ItemId = movie.Id,
            Kind = IntroOutroMediaKind.Movie,
            TvdbId = GetProviderId(movie, "Tvdb"),
            TmdbId = GetProviderId(movie, "Tmdb"),
            ImdbId = GetProviderId(movie, "Imdb"),
            RuntimeTicks = runtime
        };
    }

    public static IntroOutroLookupRequest? FromEpisode(
        Episode episode,
        Series? series,
        bool allowMissingRuntime = false)
    {
        var runtime = episode.RunTimeTicks ?? 0;
        if (series is null
            || runtime <= 0 && !allowMissingRuntime
            || episode.ParentIndexNumber is null
            || episode.IndexNumber is null)
        {
            return null;
        }

        return new IntroOutroLookupRequest
        {
            ItemId = episode.Id,
            Kind = IntroOutroMediaKind.Episode,
            TvdbId = GetProviderId(series, "Tvdb"),
            TmdbId = GetProviderId(series, "Tmdb"),
            ImdbId = GetProviderId(series, "Imdb"),
            SeasonNumber = episode.ParentIndexNumber.Value,
            EpisodeNumber = episode.IndexNumber.Value,
            DisplayOrder = series.DisplayOrder,
            RuntimeTicks = runtime
        };
    }

    private static string? GetProviderId(MediaBrowser.Controller.Entities.BaseItem item, string key)
    {
        if (item.ProviderIds is null || !item.ProviderIds.TryGetValue(key, out var value))
        {
            return null;
        }

        value = value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
