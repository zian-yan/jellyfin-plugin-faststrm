using System;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace FastSTRM.Ratings.Core;

public static class RatingsHostInfo
{
    private static Version _serverVersion = new(12, 0, 0);

    public static Version ServerVersion => _serverVersion;

    internal static void Initialize(IServerApplicationHost? host)
    {
        try
        {
            if (host?.ApplicationVersion is { } version && version.Major > 0)
            {
                _serverVersion = version;
            }
        }
        catch
        {
        }
    }

    public static string? GetProviderId(BaseItem? item, MetadataProvider provider)
    {
        if (item is null)
        {
            return null;
        }

        try
        {
            return item.TryGetProviderId(provider, out var id) && !string.IsNullOrWhiteSpace(id) ? id : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? GetProviderId(BaseItem? item, string name)
    {
        if (item is null)
        {
            return null;
        }

        try
        {
            return item.TryGetProviderId(name, out var id) && !string.IsNullOrWhiteSpace(id) ? id : null;
        }
        catch
        {
            return null;
        }
    }
}
