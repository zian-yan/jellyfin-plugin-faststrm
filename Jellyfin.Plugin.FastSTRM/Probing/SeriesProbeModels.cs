using System;
using System.Collections.Generic;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;

namespace FastSTRM.Probing;

/// <summary>
/// Result of asking <see cref="ProbeService"/> to start a series-scoped probe.
/// </summary>
public enum SeriesProbeStartResult
{
    Started,
    Busy,
    NotFound
}

/// <summary>
/// A snapshot of the series probe state for a single series. <see cref="Total"/>, <see cref="Probed"/>
/// and <see cref="Unprobed"/> are computed from the live library; the remaining counters belong to
/// the most recent run for that series.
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
    string Message);

/// <summary>
/// Selection rules for the admin-only single-series probe. Only items below the selected series that
/// are .strm files without any probed stream information may be filled in. Items that already have
/// stream information are never selected, so the probe can never overwrite probed data.
/// </summary>
internal static class SeriesProbeSelection
{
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
