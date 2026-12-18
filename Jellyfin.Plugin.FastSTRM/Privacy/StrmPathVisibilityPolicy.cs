using System;
using FastSTRM.Configuration;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;

namespace FastSTRM.Privacy;

internal static class StrmPathVisibilityPolicy
{
    internal static bool CanSeeFullPath(PluginConfiguration? configuration, User? user)
    {
        if (configuration?.EnableStrmPathPrivacy != true)
        {
            return true;
        }

        if (user is not null && user.HasPermission(PermissionKind.IsAdministrator))
        {
            return true;
        }

        if (user is null || configuration.StrmPathAllowedUserIds is not { } allowed)
        {
            return false;
        }

        for (var i = 0; i < allowed.Count; i++)
        {
            if (allowed[i] == user.Id)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool ShouldMask(PluginConfiguration? configuration, User? user)
        => !CanSeeFullPath(configuration, user);
}
