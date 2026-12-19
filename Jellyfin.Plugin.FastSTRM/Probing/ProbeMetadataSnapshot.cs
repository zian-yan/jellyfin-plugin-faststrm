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
/// Probing runs through <see cref="BaseItem.RefreshMetadata(MetadataRefreshOptions, System.Threading.CancellationToken)"/>
/// with <c>MetadataRefreshMode.FullRefresh</c> and <c>EnableRemoteContentProbe</c>, so the
/// embedded-metadata stage of <c>FFProbeVideoInfo.FetchEmbeddedInfo</c> runs as well. That
/// stage assigns fields such as <c>Name</c> (when the library option "Enable embedded titles"
/// is on) and <c>ForcedSortName</c> unconditionally, which replaces the scraped metadata of
/// a newly imported item with whatever title the media file carries. A probe is only meant
/// to add stream info, so everything captured here is put back afterwards.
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
    /// Puts the captured values back and returns <c>true</c> when something changed.
    /// The caller is responsible for persisting the restored item.
    /// </summary>
    public bool Restore(BaseItem item)
    {
        var changed = false;

        changed |= Set(item.Name, _name, value => item.Name = value!);
        changed |= Set(item.OriginalTitle, _originalTitle, value => item.OriginalTitle = value!);
        changed |= Set(item.HomePageUrl, _homePageUrl, value => item.HomePageUrl = value!);
        changed |= Set(item.OriginalLanguage, _originalLanguage, value => item.OriginalLanguage = value!);
        changed |= Set(item.CommunityRating, _communityRating, value => item.CommunityRating = value);
        changed |= Set(item.EndDate, _endDate, value => item.EndDate = value);
        changed |= SetArray(item.Genres, _genres, value => item.Genres = value);
        changed |= Set(item.IndexNumber, _indexNumber, value => item.IndexNumber = value);
        changed |= Set(item.OfficialRating, _officialRating, value => item.OfficialRating = value!);
        changed |= Set(item.CustomRating, _customRating, value => item.CustomRating = value!);
        changed |= Set(item.Tagline, _tagline, value => item.Tagline = value!);
        changed |= Set(item.Overview, _overview, value => item.Overview = value!);
        changed |= Set(item.ParentIndexNumber, _parentIndexNumber, value => item.ParentIndexNumber = value);
        changed |= Set(item.PremiereDate, _premiereDate, value => item.PremiereDate = value);
        changed |= Set(item.ProductionYear, _productionYear, value => item.ProductionYear = value);
        changed |= SetArray(item.Studios, _studios, value => item.Studios = value);
        changed |= SetArray(item.Tags, _tags, value => item.Tags = value);
        changed |= SetArray(item.ProductionLocations, _productionLocations, value => item.ProductionLocations = value);
        changed |= Set(item.CriticRating, _criticRating, value => item.CriticRating = value);
        changed |= Set(item.ForcedSortName, _forcedSortName, value => item.ForcedSortName = value!);
        changed |= SetRemoteTrailers(item);
        changed |= SetProviderIds(item);
        changed |= Set(item.PreferredMetadataCountryCode, _preferredMetadataCountryCode, value => item.PreferredMetadataCountryCode = value!);
        changed |= Set(item.PreferredMetadataLanguage, _preferredMetadataLanguage, value => item.PreferredMetadataLanguage = value!);

        if (item is Video video)
        {
            changed |= SetNullableArray(video.SubtitleFiles, _subtitleFiles, value => video.SubtitleFiles = value!);
            changed |= SetNullableArray(video.AudioFiles, _audioFiles, value => video.AudioFiles = value!);
        }

        return changed;
    }

    private bool SetRemoteTrailers(BaseItem item)
    {
        var current = item.RemoteTrailers;
        if (SameReferences(current, _remoteTrailers))
        {
            return false;
        }

        item.RemoteTrailers = _remoteTrailers ?? Array.Empty<MediaUrl>();
        return true;
    }

    private bool SetProviderIds(BaseItem item)
    {
        var current = item.ProviderIds;
        if (current.Count == _providerIds.Count
            && _providerIds.All(pair => current.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal)))
        {
            return false;
        }

        item.ProviderIds = new Dictionary<string, string>(_providerIds, StringComparer.OrdinalIgnoreCase);
        return true;
    }

    private static string[] Copy(string[]? values)
        => values is null ? Array.Empty<string>() : (string[])values.Clone();

    private static bool Set<T>(T current, T saved, Action<T> apply)
    {
        if (EqualityComparer<T>.Default.Equals(current, saved))
        {
            return false;
        }

        apply(saved);
        return true;
    }

    private static bool SetArray(string[]? current, string[] saved, Action<string[]> apply)
    {
        if (current is not null && current.SequenceEqual(saved, StringComparer.Ordinal))
        {
            return false;
        }

        apply(saved);
        return true;
    }

    private static bool SetNullableArray(string[]? current, string[]? saved, Action<string[]?> apply)
    {
        if (ReferenceEquals(current, saved)
            || (current is not null && saved is not null && current.SequenceEqual(saved, StringComparer.Ordinal)))
        {
            return false;
        }

        apply(saved is null ? null : (string[])saved.Clone());
        return true;
    }

    private static bool SameReferences<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
        => ReferenceEquals(left, right)
           || (left is not null && right is not null && left.SequenceEqual(right));
}
