using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Core;
using FastSTRM.Ratings.Models;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Ratings.Sources;

public sealed class SourceContext
{
    public required RatingsConfiguration Config { get; init; }

    public required RatingsHttp Http { get; init; }

    public required ILogger Logger { get; init; }

    public required WikidataHelper Wikidata { get; init; }
}

public sealed class SourceResult
{
    public List<RatingEntry> Ratings { get; } = new();

    public List<string> Badges { get; } = new();

    public string? Title { get; set; }

    public int? Year { get; set; }

    public string? Error { get; set; }

    public int? HttpStatus { get; set; }

    public bool Success { get; set; } = true;

    public static SourceResult Failed(string error, int? httpStatus = null)
        => new() { Success = false, Error = error, HttpStatus = httpStatus };

    public static SourceResult Empty() => new();
}

public interface IRatingSource
{
    string Key { get; }

    int Order { get; }

    bool IsEnabled(RatingsConfiguration config);

    Task<SourceResult> FetchAsync(RatingQuery query, SourceContext context, CancellationToken cancellationToken);
}

internal static class SourceParse
{
    public static double? ToDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        raw = raw.Trim().Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
