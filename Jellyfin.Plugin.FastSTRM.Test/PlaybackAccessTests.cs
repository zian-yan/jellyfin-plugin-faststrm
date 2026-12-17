using System;
using System.Collections.Generic;
using System.Reflection;
using FastSTRM.Playback;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Xunit;

namespace FastSTRM.Test;

public sealed class PlaybackAccessTests
{
    [Fact]
    public void UserScopedLookupIsUsedAndDeniedUserNeverGetsAnUncheckedFallback()
    {
        var itemId = Guid.NewGuid();
        var allowedId = Guid.NewGuid();
        var allowed = new User("allowed", "test", "unused") { Id = allowedId };
        var denied = new User("denied", "test", "unused") { Id = Guid.NewGuid() };
        var item = new Video { Id = itemId, Name = "restricted item" };
        var calls = new List<string>();
        var fake = (FakeLibraryManager)DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ILibraryManager proxy = (ILibraryManager)(object)fake;
        fake.Handler = (method, arguments) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemById))
            {
                if (arguments is { Length: 2 } && arguments[1] is User user)
                {
                    calls.Add("scoped");
                    return user.Id == allowedId ? item : null;
                }

                calls.Add("unscoped");
                return item;
            }

            throw new NotSupportedException(method.Name);
        };

        Assert.Same(item, PlaybackAccess.GetAuthorizedItem(proxy, itemId, allowed));
        Assert.Null(PlaybackAccess.GetAuthorizedItem(proxy, itemId, denied));
        Assert.Null(PlaybackAccess.GetAuthorizedItem(proxy, itemId, null));
        Assert.DoesNotContain("unscoped", calls);
    }

    [Fact]
    public void FailedOrMismatchedLookupFailsClosed()
    {
        var itemId = Guid.NewGuid();
        var user = new User("denied", "test", "unused") { Id = Guid.NewGuid() };
        var fake = (FakeLibraryManager)DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ILibraryManager proxy = (ILibraryManager)(object)fake;
        fake.Handler = (_, _) => throw new InvalidOperationException("host denied");

        Assert.Null(PlaybackAccess.GetAuthorizedItem(proxy, itemId, user));
        Assert.Null(PlaybackAccess.GetAuthorizedItem(proxy, Guid.Empty, user));
    }

    public class FakeLibraryManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }
}
