using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Models;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Ratings.Sources;

public sealed partial class DoubanSource : IRatingSource
{
    private static readonly Dictionary<string, string> DoubanHeaders = new()
    {
        ["Referer"] = "https://movie.douban.com/"
    };

    public string Key => "douban";

    public int Order => 120;

    public bool IsEnabled(RatingsConfiguration config) => config.EnableDouban;

    public async Task<SourceResult> FetchAsync(RatingQuery query, SourceContext context, CancellationToken cancellationToken)
    {
        var subjectId = await ResolveSubjectIdAsync(query, context, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(subjectId))
        {
            return SourceResult.Empty();
        }

        var url = $"https://movie.douban.com/subject/{subjectId}/";
        var page = await context.Http.GetAsync(url, context.Config, context.Logger, DoubanHeaders, cancellationToken)
            .ConfigureAwait(false);

        if (!page.Ok)
        {
            return SourceResult.Failed($"douban: HTTP {page.Status} {page.Error}".Trim(), page.Status);
        }

        var match = RatingNumRegex().Match(page.Body);
        if (!match.Success)
        {
            return SourceResult.Empty();
        }

        var score = SourceParse.ToDouble(match.Groups[1].Value);
        if (score is null or <= 0)
        {
            return SourceResult.Empty();
        }

        var result = new SourceResult();
        var entry = RatingEntry.Create("Douban", Logos.Douban, score.Value * 10, 100, url, 120);
        entry.Display = (score.Value * 10).ToString("0", CultureInfo.InvariantCulture);
        result.Ratings.Add(entry);
        return result;
    }

    private async Task<string?> ResolveSubjectIdAsync(RatingQuery query, SourceContext context, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(query.Title))
        {
            var suggestUrl = "https://movie.douban.com/j/subject_suggest?q=" + Uri.EscapeDataString(query.Title!);
            var suggest = await context.Http.GetAsync(suggestUrl, context.Config, context.Logger, DoubanHeaders, ct)
                .ConfigureAwait(false);

            if (suggest.Ok)
            {
                try
                {
                    using var doc = JsonDocument.Parse(suggest.Body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                    {
                        var first = doc.RootElement[0];
                        if (first.TryGetProperty("url", out var urlProperty)
                            && urlProperty.GetString() is { } link)
                        {
                            var match = SubjectUrlRegex().Match(link);
                            if (match.Success)
                            {
                                return match.Groups[1].Value;
                            }
                        }
                    }
                }
                catch (JsonException ex)
                {
                    context.Logger.LogDebug(ex, "[Ratings] 豆瓣 suggest 解析失败");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(query.ImdbId))
        {
            var raw = await context.Wikidata.GetDoubanIdAsync(query.ImdbId!, context.Config, context.Logger, ct)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var match = SubjectUrlRegex().Match(raw!);
                return match.Success ? match.Groups[1].Value : new string(Array.FindAll(raw!.ToCharArray(), char.IsDigit));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Title))
        {
            var searchUrl = "https://movie.douban.com/subject_search?search_text="
                + Uri.EscapeDataString(query.Title!);
            var search = await context.Http.GetAsync(searchUrl, context.Config, context.Logger, DoubanHeaders, ct)
                .ConfigureAwait(false);

            if (search.Ok)
            {
                var match = SubjectUrlRegex().Match(search.Body);
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
        }

        return null;
    }

    [GeneratedRegex(@"class=""rating_num""[^>]*>\s*([\d.]+)", RegexOptions.Compiled)]
    private static partial Regex RatingNumRegex();

    [GeneratedRegex(@"subject/(\d+)", RegexOptions.Compiled)]
    private static partial Regex SubjectUrlRegex();
}
