using System;
using System.Globalization;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace FastSTRM.IntroOutro;

internal static class IntroOutroItemLabel
{
    public static string Format(BaseItem item, ILibraryManager? libraryManager = null)
    {
        var raw = item switch
        {
            Episode episode => FormatEpisode(episode, libraryManager),
            Movie movie => FormatMovie(movie),
            _ => CleanText(item.Name)
        };

        if (string.IsNullOrEmpty(raw))
        {
            raw = item.Id != Guid.Empty ? item.Id.ToString("N") : "(unnamed)";
        }

        return LogSafe.Sanitize(raw, LogSafe.MaxLoggedLength);
    }

    public static BaseItem CreateSegmentRunItem(BaseItem item, string? displayLabel = null)
    {
        var label = string.IsNullOrWhiteSpace(displayLabel)
            ? Format(item)
            : LogSafe.Sanitize(displayLabel.Trim(), LogSafe.MaxLoggedLength);

        return item switch
        {
            Episode episode => new Episode
            {
                Id = episode.Id,
                Name = label,
                Path = label,
                ParentId = episode.ParentId,
                SeriesId = episode.SeriesId,
                SeriesName = TryGetDirectSeriesName(episode),
                SeasonId = episode.SeasonId,
                ParentIndexNumber = episode.ParentIndexNumber,
                IndexNumber = episode.IndexNumber,
                IndexNumberEnd = episode.IndexNumberEnd,
                RunTimeTicks = episode.RunTimeTicks,
                ProductionYear = episode.ProductionYear
            },
            Movie movie => new Movie
            {
                Id = movie.Id,
                Name = label,
                Path = label,
                ParentId = movie.ParentId,
                RunTimeTicks = movie.RunTimeTicks,
                ProductionYear = movie.ProductionYear
            },
            _ => item
        };
    }

    private static string? FormatEpisode(Episode episode, ILibraryManager? libraryManager)
    {
        var seriesName = ResolveSeriesName(episode, libraryManager);
        var episodeCode = FormatEpisodeCode(episode);
        var episodeName = CleanText(episode.Name);

        if (!string.IsNullOrEmpty(seriesName))
        {
            if (!string.IsNullOrEmpty(episodeCode))
            {
                return $"{seriesName} {episodeCode}";
            }

            if (!string.IsNullOrEmpty(episodeName)
                && !string.Equals(episodeName, seriesName, StringComparison.OrdinalIgnoreCase))
            {
                return $"{seriesName} - {episodeName}";
            }

            return seriesName;
        }

        if (!string.IsNullOrEmpty(episodeCode))
        {
            return string.IsNullOrEmpty(episodeName)
                ? episodeCode
                : $"{episodeName} {episodeCode}";
        }

        return episodeName;
    }

    private static string? FormatMovie(Movie movie)
    {
        var title = CleanText(movie.Name);
        if (string.IsNullOrEmpty(title))
        {
            return null;
        }

        if (movie.ProductionYear is > 0)
        {
            var yearSuffix = string.Create(CultureInfo.InvariantCulture, $"({movie.ProductionYear.Value})");
            if (!title.EndsWith(yearSuffix, StringComparison.Ordinal))
            {
                return $"{title} {yearSuffix}";
            }
        }

        return title;
    }

    private static string? ResolveSeriesName(Episode episode, ILibraryManager? libraryManager)
    {
        var direct = CleanText(TryGetDirectSeriesName(episode));
        if (!string.IsNullOrEmpty(direct))
        {
            return direct;
        }

        if (libraryManager is not null && episode.SeriesId != Guid.Empty)
        {
            try
            {
                var fromLibrary = CleanText(libraryManager.GetItemById(episode.SeriesId)?.Name);
                if (!string.IsNullOrEmpty(fromLibrary))
                {
                    return fromLibrary;
                }
            }
            catch
            {
            }
        }

        try
        {
            return CleanText(episode.Series?.Name);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetDirectSeriesName(Episode episode)
    {
        try
        {
            return episode.SeriesName;
        }
        catch
        {
            return null;
        }
    }

    private static string? FormatEpisodeCode(Episode episode)
    {
        var season = episode.ParentIndexNumber;
        var number = episode.IndexNumber;
        var end = episode.IndexNumberEnd;

        if (season is >= 0 && number is >= 0)
        {
            return end is > 0 && end.Value > number.Value
                ? string.Create(CultureInfo.InvariantCulture, $"S{season.Value}E{number.Value}-E{end.Value}")
                : string.Create(CultureInfo.InvariantCulture, $"S{season.Value}E{number.Value}");
        }

        if (number is >= 0)
        {
            return end is > 0 && end.Value > number.Value
                ? string.Create(CultureInfo.InvariantCulture, $"E{number.Value}-E{end.Value}")
                : string.Create(CultureInfo.InvariantCulture, $"E{number.Value}");
        }

        return null;
    }

    private static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }
}
