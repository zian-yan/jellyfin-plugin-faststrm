using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Probing;

/// <summary>
/// Snapshots the metadata fields that Jellyfin's video probe may rewrite while it
/// fills in stream information for a <c>.strm</c> item.
/// <para>
/// Probing invokes the built-in <c>ProbeProvider</c> directly (falling back to
/// <see cref="BaseItem.RefreshMetadata(MetadataRefreshOptions, System.Threading.CancellationToken)"/>
/// only when it cannot be resolved) with <c>MetadataRefreshMode.FullRefresh</c> and
/// <c>EnableRemoteContentProbe</c>, so the embedded-metadata stage of
/// <c>FFProbeVideoInfo.FetchEmbeddedInfo</c> runs as well. That stage assigns fields such as
/// <c>Name</c> (when the library option "Enable embedded titles" is on) and
/// <c>ForcedSortName</c> unconditionally, which replaces the scraped metadata of an already
/// scraped item with whatever title the media file carries. A probe is only meant to add
/// stream info, so pre-existing values captured here are put back afterwards. Empty snapshot
/// values are intentionally ignored so metadata produced during the probe is not erased, and
/// provider IDs are merged rather than replaced.
/// </para>
/// </summary>
internal sealed class ProbeMetadataSnapshot
{
    private readonly string? _name;
    private readonly string? _originalTitle;
    private readonly string? _homePageUrl;
    private readonly string? _originalLanguage;
    private readonly float? _communityRating;
    private readonly DateTime? _endDate;
    private readonly string[] _genres;
    private readonly int? _indexNumber;
    private readonly string? _officialRating;
    private readonly string? _customRating;
    private readonly string? _tagline;
    private readonly string? _overview;
    private readonly int? _parentIndexNumber;
    private readonly DateTime? _premiereDate;
    private readonly int? _productionYear;
    private readonly string[] _studios;
    private readonly string[] _tags;
    private readonly string[] _productionLocations;
    private readonly float? _criticRating;
    private readonly string? _forcedSortName;
    private readonly IReadOnlyList<MediaUrl>? _remoteTrailers;
    private readonly Dictionary<string, string> _providerIds;
    private readonly string? _preferredMetadataCountryCode;
    private readonly string? _preferredMetadataLanguage;
    private readonly string[]? _subtitleFiles;
    private readonly string[]? _audioFiles;

    private ProbeMetadataSnapshot(BaseItem item)
    {
        _name = item.Name;
        _originalTitle = item.OriginalTitle;
        _homePageUrl = item.HomePageUrl;
        _originalLanguage = item.OriginalLanguage;
        _communityRating = item.CommunityRating;
        _endDate = item.EndDate;
        _genres = Copy(item.Genres);
        _indexNumber = item.IndexNumber;
        _officialRating = item.OfficialRating;
        _customRating = item.CustomRating;
        _tagline = item.Tagline;
        _overview = item.Overview;
        _parentIndexNumber = item.ParentIndexNumber;
        _premiereDate = item.PremiereDate;
        _productionYear = item.ProductionYear;
        _studios = Copy(item.Studios);
        _tags = Copy(item.Tags);
        _productionLocations = Copy(item.ProductionLocations);
        _criticRating = item.CriticRating;
        _forcedSortName = item.ForcedSortName;
        _remoteTrailers = item.RemoteTrailers?.ToArray();
        _providerIds = new Dictionary<string, string>(item.ProviderIds, StringComparer.OrdinalIgnoreCase);
        _preferredMetadataCountryCode = item.PreferredMetadataCountryCode;
        _preferredMetadataLanguage = item.PreferredMetadataLanguage;
        if (item is Video video)
        {
            _subtitleFiles = video.SubtitleFiles?.ToArray();
            _audioFiles = video.AudioFiles?.ToArray();
        }
    }

    public static ProbeMetadataSnapshot Capture(BaseItem item) => new(item);

    /// <summary>
    /// Puts captured pre-existing values back and returns <c>true</c> when something changed.
    /// Empty snapshot values are left untouched so newly scraped metadata survives the probe.
    /// The caller is responsible for persisting the restored item.
    /// </summary>
    public bool Restore(BaseItem item)
    {
        var changed = false;

        changed |= SetString(item.Name, _name, value => item.Name = value);
        changed |= SetString(item.OriginalTitle, _originalTitle, value => item.OriginalTitle = value);
        changed |= SetString(item.HomePageUrl, _homePageUrl, value => item.HomePageUrl = value);
        changed |= SetString(item.OriginalLanguage, _originalLanguage, value => item.OriginalLanguage = value);
        changed |= SetValue(item.CommunityRating, _communityRating, value => item.CommunityRating = value);
        changed |= SetValue(item.EndDate, _endDate, value => item.EndDate = value);
        changed |= SetArray(item.Genres, _genres, value => item.Genres = value);
        changed |= SetValue(item.IndexNumber, _indexNumber, value => item.IndexNumber = value);
        changed |= SetString(item.OfficialRating, _officialRating, value => item.OfficialRating = value);
        changed |= SetString(item.CustomRating, _customRating, value => item.CustomRating = value);
        changed |= SetString(item.Tagline, _tagline, value => item.Tagline = value);
        changed |= SetString(item.Overview, _overview, value => item.Overview = value);
        changed |= SetValue(item.ParentIndexNumber, _parentIndexNumber, value => item.ParentIndexNumber = value);
        changed |= SetValue(item.PremiereDate, _premiereDate, value => item.PremiereDate = value);
        changed |= SetValue(item.ProductionYear, _productionYear, value => item.ProductionYear = value);
        changed |= SetArray(item.Studios, _studios, value => item.Studios = value);
        changed |= SetArray(item.Tags, _tags, value => item.Tags = value);
        changed |= SetArray(item.ProductionLocations, _productionLocations, value => item.ProductionLocations = value);
        changed |= SetValue(item.CriticRating, _criticRating, value => item.CriticRating = value);
        changed |= SetString(item.ForcedSortName, _forcedSortName, value => item.ForcedSortName = value);
        changed |= SetRemoteTrailers(item);
        changed |= MergeProviderIds(item);
        changed |= SetString(item.PreferredMetadataCountryCode, _preferredMetadataCountryCode, value => item.PreferredMetadataCountryCode = value);
        changed |= SetString(item.PreferredMetadataLanguage, _preferredMetadataLanguage, value => item.PreferredMetadataLanguage = value);

        if (item is Video video)
        {
            changed |= SetNullableArray(video.SubtitleFiles, _subtitleFiles, value => video.SubtitleFiles = value!);
            changed |= SetNullableArray(video.AudioFiles, _audioFiles, value => video.AudioFiles = value!);
        }

        return changed;
    }

    private bool SetRemoteTrailers(BaseItem item)
    {
        if (_remoteTrailers is not { Count: > 0 })
        {
            return false;
        }

        var current = item.RemoteTrailers;
        if (SameReferences(current, _remoteTrailers))
        {
            return false;
        }

        item.RemoteTrailers = _remoteTrailers.ToArray();
        return true;
    }

    private bool MergeProviderIds(BaseItem item)
    {
        if (_providerIds.Count == 0)
        {
            return false;
        }

        var merged = new Dictionary<string, string>(item.ProviderIds, StringComparer.OrdinalIgnoreCase);
        var changed = false;

        foreach (var pair in _providerIds)
        {
            if (merged.TryGetValue(pair.Key, out var value)
                && string.Equals(value, pair.Value, StringComparison.Ordinal))
            {
                continue;
            }

            merged[pair.Key] = pair.Value;
            changed = true;
        }

        if (!changed)
        {
            return false;
        }

        item.ProviderIds = merged;
        return true;
    }

    private static string[] Copy(string[]? values)
        => values is null ? Array.Empty<string>() : (string[])values.Clone();

    private static bool SetString(string? current, string? saved, Action<string> apply)
    {
        if (string.IsNullOrWhiteSpace(saved) || string.Equals(current, saved, StringComparison.Ordinal))
        {
            return false;
        }

        apply(saved!);
        return true;
    }

    private static bool SetValue<T>(T? current, T? saved, Action<T> apply)
        where T : struct
    {
        if (!saved.HasValue
            || (current.HasValue && EqualityComparer<T>.Default.Equals(current.Value, saved.Value)))
        {
            return false;
        }

        apply(saved.Value);
        return true;
    }

    private static bool SetArray(string[]? current, string[] saved, Action<string[]> apply)
    {
        if (saved.Length == 0)
        {
            return false;
        }

        if (current is not null && current.SequenceEqual(saved, StringComparer.Ordinal))
        {
            return false;
        }

        apply((string[])saved.Clone());
        return true;
    }

    private static bool SetNullableArray(string[]? current, string[]? saved, Action<string[]?> apply)
    {
        if (saved is not { Length: > 0 })
        {
            return false;
        }

        if (ReferenceEquals(current, saved)
            || (current is not null && current.SequenceEqual(saved, StringComparer.Ordinal)))
        {
            return false;
        }

        apply((string[])saved.Clone());
        return true;
    }

    private static bool SameReferences<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
        => ReferenceEquals(left, right)
           || (left is not null && right is not null && left.SequenceEqual(right));
}
