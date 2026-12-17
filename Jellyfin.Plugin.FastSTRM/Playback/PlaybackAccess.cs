using System;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;

namespace FastSTRM.Playback;

// Object-level access comes from the host that owns user policies and library
// mapping. The checked lookup returns null when the user may not see the item;
// playback rewrites never fall back to an unchecked lookup.
internal static class PlaybackAccess
{
    private const string UserIdClaim = "Jellyfin-UserId";

    internal static User? ResolveUser(HttpContext context, IUserManager userManager)
    {
        if (context.User?.Identity?.IsAuthenticated != true
            || !Guid.TryParse(context.User.FindFirst(UserIdClaim)?.Value, out var userId)
            || userId == Guid.Empty)
        {
            return null;
        }

        try
        {
            var user = userManager.GetUserById(userId);
            return user is not null && user.Id == userId ? user : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static User? ResolveUser(AuthorizationInfo? authorization)
    {
        if (authorization is not { IsAuthenticated: true, User: { } user }
            || user.Id == Guid.Empty)
        {
            return null;
        }

        return user;
    }

    internal static BaseItem? GetAuthorizedItem(
        ILibraryManager libraryManager,
        Guid itemId,
        User? user)
    {
        if (libraryManager is null || user is null || user.Id == Guid.Empty || itemId == Guid.Empty)
        {
            return null;
        }

        try
        {
            var item = libraryManager.GetItemById<BaseItem>(itemId, user);
            return item is not null && item.Id == itemId ? item : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static bool IsAuthorized(
        ILibraryManager libraryManager,
        BaseItem item,
        User? user)
        => item is not null && GetAuthorizedItem(libraryManager, item.Id, user) is not null;
}
