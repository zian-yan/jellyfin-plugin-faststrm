using System;
using System.Collections.Generic;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace FastSTRM.Probing;

/// <summary>
/// Result of asking <see cref="ProbeService"/> to start a single-item probe.
/// </summary>
public enum SeriesProbeStartResult
{
    Started,
    Busy,
    NotFound
}

/// <summary>
/// A snapshot of the single-item probe state for a series or a movie. <see cref="Total"/>,
/// <see cref="Probed"/> and <see cref="Unprobed"/> are computed from the live library; the
/// remaining counters belong to the most recent run for that item. <see cref="ItemKind"/> is
/// "Series" or "Movie" and tells the Web detail card which wording to use; the Series* fields
/// keep their historical name so the existing series endpoint response stays compatible.
/// </summary>
public sealed record SeriesProbeStatus(
    Guid SeriesId,
    string SeriesName,
    string State,
    bool Success,
    int Total,
    int Probed,
    int Unprobed,
    int RunTotal,
    int Processed,
    int Supplemented,
    int Failed,
    string Message,
    string ItemKind = "Series",
    string MessageCode = "None")
{
    public Guid ItemId => SeriesId;

    public string ItemName => SeriesName;
}

/// <summary>
/// Selection rules for the admin-only single-item probe. Only items belonging to the selected
/// series or movie that are .strm files without any probed stream information may be filled in.
/// Items that already have stream information are never selected, so the probe can never
/// overwrite probed data.
/// </summary>
internal static class SeriesProbeSelection
{
    internal static bool IsProbeTarget(BaseItem? item)
        => item is Series or Movie;

    internal static bool IsCandidate(BaseItem? item)
        => item is not null
           && StrmItem.IsStrm(item)
           && !StrmItem.HasStreamInfo(item);

    internal static IReadOnlyList<BaseItem> SelectCandidates(IEnumerable<BaseItem> items)
    {
        var candidates = new List<BaseItem>();

        foreach (var item in items)
        {
            if (IsCandidate(item))
            {
                candidates.Add(item);
            }
        }

        return candidates;
    }
}
