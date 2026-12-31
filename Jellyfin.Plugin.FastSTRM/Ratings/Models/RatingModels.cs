using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FastSTRM.Ratings.Models;

public sealed class RatingEntry
{
    public string Source { get; set; } = string.Empty;

    public string Logo { get; set; } = string.Empty;

    public double? Value { get; set; }

    public int? Scale { get; set; }

    public string Display { get; set; } = string.Empty;

    public string? Url { get; set; }

    public int Order { get; set; } = 100;

    public string? Scope { get; set; }

    public static RatingEntry Create(
        string source,
        string logo,
        double? value,
        int? scale,
        string? url = null,
        int order = 100,
        string? scope = null)
    {
        return new RatingEntry
        {
            Source = source,
            Logo = logo,
            Value = value,
            Scale = scale,
            Display = value is null
                ? string.Empty
                : value.Value.ToString(scale is 100 or 5 ? "0.#" : "0.0", CultureInfo.InvariantCulture),
            Url = url,
            Order = order,
            Scope = scope
        };
    }
}

public sealed class RatingsResponse
{
    public Guid? ItemId { get; set; }

    public string MediaType { get; set; } = "movie";

    public string? TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public string? Title { get; set; }

    public int? Year { get; set; }

    public int? Season { get; set; }

    public int? Episode { get; set; }

    public List<RatingEntry> Ratings { get; set; } = new();

    public List<string> Badges { get; set; } = new();

    public bool FromCache { get; set; }

    public bool? Partial { get; set; }

    public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<string> Errors { get; set; } = new();

    public string? Message { get; set; }
}

public sealed class RatingQuery
{
    public const string CacheSchemaVersion = "s1";

    public Guid? ItemId { get; set; }

    public string MediaType { get; set; } = "movie";

    public string? TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public string? Title { get; set; }

    public int? Year { get; set; }

    public int? Season { get; set; }

    public int? Episode { get; set; }

    public bool IsEpisode => Episode.HasValue && Season.HasValue;

    public bool IsSeason => !IsEpisode && Season.HasValue;

    public bool HasAnyId => !string.IsNullOrWhiteSpace(TmdbId) || !string.IsNullOrWhiteSpace(ImdbId);

    public static string? SanitizeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmed = id.Trim();
        if (trimmed.Length > 32)
        {
            return null;
        }

        foreach (var ch in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-')
            {
                return null;
            }
        }

        return trimmed;
    }

    public string CacheKey()
    {
        var builder = new StringBuilder();
        builder.Append(CacheSchemaVersion).Append('|');
        builder.Append(MediaType).Append('|');
        builder.Append(TmdbId ?? "-").Append('|');
        builder.Append(ImdbId ?? "-").Append('|');
        builder.Append(Season?.ToString(CultureInfo.InvariantCulture) ?? "-").Append('|');
        builder.Append(Episode?.ToString(CultureInfo.InvariantCulture) ?? "-");
        return builder.ToString();
    }

    public RatingQuery Clone() => new()
    {
        ItemId = ItemId,
        MediaType = MediaType,
        TmdbId = TmdbId,
        ImdbId = ImdbId,
        Title = Title,
        Year = Year,
        Season = Season,
        Episode = Episode
    };
}

public sealed class ClientConfigDto
{
    public bool HideBuiltInRatings { get; set; } = true;

    public bool ShowSourceTooltip { get; set; } = true;

    public int MaxRatingsPerItem { get; set; } = 6;

    public string PluginVersion { get; set; } = "1.0.0";

    public bool WebInjectionActive { get; set; }

    public string[] Sources { get; set; } = Array.Empty<string>();
}
