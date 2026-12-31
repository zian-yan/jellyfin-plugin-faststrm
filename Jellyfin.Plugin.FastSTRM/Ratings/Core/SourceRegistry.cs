using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Models;
using FastSTRM.Ratings.Sources;

namespace FastSTRM.Ratings.Core;

public sealed class SourceRegistry
{
    private readonly Func<RatingQuery, SourceContext, CancellationToken, Task<string?>> _imdbResolver;

    public SourceRegistry()
    {
        var tmdb = new TmdbSource();
        var mdblist = new MdbListSource();
        Tmdb = tmdb;
        MdbList = mdblist;
        _imdbResolver = tmdb.ResolveImdbIdAsync;
        All = new IRatingSource[]
        {
            tmdb,
            mdblist,
            new AniListSource(),
            new KinopoiskSource(),
            new DoubanSource(),
            new AllocineSource(),
            new CertificationsSource()
        };
    }

    internal SourceRegistry(
        IRatingSource tmdb,
        IRatingSource mdblist,
        IReadOnlyList<IRatingSource> all,
        Func<RatingQuery, SourceContext, CancellationToken, Task<string?>>? imdbResolver = null)
    {
        Tmdb = tmdb;
        MdbList = mdblist;
        All = all;
        _imdbResolver = imdbResolver ?? ((_, _, _) => Task.FromResult<string?>(null));
    }

    public IRatingSource Tmdb { get; }

    public IRatingSource MdbList { get; }

    public IReadOnlyList<IRatingSource> All { get; }

    public Task<string?> ResolveImdbIdAsync(RatingQuery query, SourceContext context, CancellationToken cancellationToken)
        => _imdbResolver(query, context, cancellationToken);
}

public static class RatingsConfigProvider
{
    private static readonly RatingsConfiguration Fallback = new();

    public static RatingsConfiguration Current => Plugin.Instance?.Configuration?.GetRatingsConfiguration() ?? Fallback;
}
