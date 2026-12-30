using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;

namespace FastSTRM.IntroOutro;

internal enum IntroOutroMediaKind
{
    Movie,
    Episode
}

[Flags]
internal enum IntroOutroSources
{
    None = 0,
    TheIntroDb = 1,
    TheOtherDb = 2,
    IntroDb = 4
}

internal enum IntroOutroDataSource
{
    TheIntroDb,
    TheOtherDb,
    IntroDb
}

internal enum IntroOutroSourceOutcome
{
    Complete,
    Inconclusive,
    DailyLimitReached,
    AmbiguousVersion
}

internal enum IntroOutroFetchOutcome
{
    Apply,
    Preserve
}

internal sealed record IntroOutroLookupRequest
{
    public Guid ItemId { get; init; }

    public IntroOutroMediaKind Kind { get; init; }

    public string? TvdbId { get; init; }

    public string? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    public string? DisplayOrder { get; init; }

    public long RuntimeTicks { get; init; }
}

internal sealed record IntroOutroRange(MediaSegmentType Type, long? StartTicks, long? EndTicks);

internal sealed record IntroOutroSegment(MediaSegmentType Type, long StartTicks, long EndTicks);

internal sealed record IntroOutroSourceResult(
    IntroOutroSourceOutcome Outcome,
    IReadOnlyList<IntroOutroRange> Ranges,
    string? Reason,
    DateTimeOffset? ResetAt = null)
{
    public static IntroOutroSourceResult Complete(IReadOnlyList<IntroOutroRange> ranges)
        => new(IntroOutroSourceOutcome.Complete, ranges, null);

    public static IntroOutroSourceResult Inconclusive(string reason)
        => new(IntroOutroSourceOutcome.Inconclusive, Array.Empty<IntroOutroRange>(), reason);

    public static IntroOutroSourceResult DailyLimitReached(DateTimeOffset resetAt)
        => new(
            IntroOutroSourceOutcome.DailyLimitReached,
            Array.Empty<IntroOutroRange>(),
            "daily limit reached",
            resetAt);

    public static IntroOutroSourceResult AmbiguousVersion(string reason)
        => new(IntroOutroSourceOutcome.AmbiguousVersion, Array.Empty<IntroOutroRange>(), reason);
}

internal interface IIntroOutroSource
{
    IntroOutroDataSource Source { get; }

    Task<IntroOutroSourceResult> LookupAsync(
        IntroOutroLookupRequest request,
        string? apiKey,
        CancellationToken cancellationToken);
}

internal sealed record IntroOutroFetchResult(
    IntroOutroFetchOutcome Outcome,
    IReadOnlyList<IntroOutroSegment> Segments,
    string? Reason,
    bool IsPartial = false)
{
    public static IntroOutroFetchResult Apply(
        IReadOnlyList<IntroOutroSegment> segments,
        bool isPartial = false)
        => new(IntroOutroFetchOutcome.Apply, segments, null, isPartial);

    public static IntroOutroFetchResult Preserve(string reason)
        => new(IntroOutroFetchOutcome.Preserve, Array.Empty<IntroOutroSegment>(), reason);
}
