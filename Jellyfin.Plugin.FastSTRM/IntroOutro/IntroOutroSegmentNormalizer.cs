using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Enums;

namespace FastSTRM.IntroOutro;

internal static class IntroOutroSegmentNormalizer
{
    public static readonly MediaSegmentType[] SupportedTypes =
    [
        MediaSegmentType.Intro,
        MediaSegmentType.Recap,
        MediaSegmentType.Outro,
        MediaSegmentType.Preview,
        MediaSegmentType.Commercial
    ];

    public static IReadOnlyDictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>> ByType(
        IEnumerable<IntroOutroRange> ranges,
        long runtimeTicks)
    {
        var grouped = new Dictionary<MediaSegmentType, List<IntroOutroSegment>>();
        if (runtimeTicks <= 0)
        {
            return grouped.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<IntroOutroSegment>)pair.Value);
        }

        foreach (var range in ranges)
        {
            if (!IsSupported(range.Type))
            {
                continue;
            }

            var start = range.StartTicks ?? 0;
            var end = range.EndTicks ?? runtimeTicks;
            if (start < 0)
            {
                start = 0;
            }

            if (end > runtimeTicks)
            {
                end = runtimeTicks;
            }

            if (start >= runtimeTicks || end <= start)
            {
                continue;
            }

            if (!grouped.TryGetValue(range.Type, out var list))
            {
                list = [];
                grouped[range.Type] = list;
            }

            list.Add(new IntroOutroSegment(range.Type, start, end));
        }

        return Merge(grouped);
    }

    public static IReadOnlyDictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>> ByTypeWithoutRuntime(
        IEnumerable<IntroOutroRange> ranges)
    {
        var grouped = new Dictionary<MediaSegmentType, List<IntroOutroSegment>>();
        foreach (var range in ranges)
        {
            if (!IsSupported(range.Type) || range.EndTicks is not { } end)
            {
                continue;
            }

            var start = range.StartTicks ?? 0;
            if (start < 0)
            {
                start = 0;
            }

            if (end <= start)
            {
                continue;
            }

            if (!grouped.TryGetValue(range.Type, out var list))
            {
                list = [];
                grouped[range.Type] = list;
            }

            list.Add(new IntroOutroSegment(range.Type, start, end));
        }

        return Merge(grouped);
    }

    private static IReadOnlyDictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>> Merge(
        Dictionary<MediaSegmentType, List<IntroOutroSegment>> grouped)
    {
        var normalized = new Dictionary<MediaSegmentType, IReadOnlyList<IntroOutroSegment>>();
        foreach (var pair in grouped)
        {
            var ordered = pair.Value
                .OrderBy(segment => segment.StartTicks)
                .ThenBy(segment => segment.EndTicks)
                .ToList();

            var merged = new List<IntroOutroSegment>(ordered.Count);
            foreach (var segment in ordered)
            {
                if (merged.Count > 0 && segment.StartTicks <= merged[^1].EndTicks)
                {
                    var previous = merged[^1];
                    if (segment.EndTicks > previous.EndTicks)
                    {
                        merged[^1] = previous with { EndTicks = segment.EndTicks };
                    }

                    continue;
                }

                merged.Add(segment);
            }

            normalized[pair.Key] = merged;
        }

        return normalized;
    }

    public static bool IsSupported(MediaSegmentType type)
        => type is MediaSegmentType.Intro
            or MediaSegmentType.Recap
            or MediaSegmentType.Outro
            or MediaSegmentType.Preview
            or MediaSegmentType.Commercial;
}
