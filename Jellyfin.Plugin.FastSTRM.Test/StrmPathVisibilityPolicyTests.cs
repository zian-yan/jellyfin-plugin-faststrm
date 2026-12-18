using System;
using System.Collections.Generic;
using FastSTRM.Configuration;
using FastSTRM.Privacy;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Xunit;

namespace FastSTRM.Test;

public sealed class StrmPathVisibilityPolicyTests
{
    [Fact]
    public void DisabledFeatureShowsPathToEveryone()
    {
        var configuration = new PluginConfiguration { EnableStrmPathPrivacy = false };
        var user = CreateUser();

        Assert.True(StrmPathVisibilityPolicy.CanSeeFullPath(configuration, user));
        Assert.False(StrmPathVisibilityPolicy.ShouldMask(configuration, user));
    }

    [Fact]
    public void AdministratorAlwaysSeesPath()
    {
        var configuration = new PluginConfiguration
        {
            EnableStrmPathPrivacy = true,
            StrmPathAllowedUserIds = new List<Guid>()
        };
        var admin = CreateUser();
        admin.SetPermission(PermissionKind.IsAdministrator, true);

        Assert.True(StrmPathVisibilityPolicy.CanSeeFullPath(configuration, admin));
    }

    [Fact]
    public void AllowlistedUserSeesPathAndOtherUsersAreMasked()
    {
        var allowed = CreateUser();
        var other = CreateUser();
        var configuration = new PluginConfiguration
        {
            EnableStrmPathPrivacy = true,
            StrmPathAllowedUserIds = new List<Guid> { allowed.Id }
        };

        Assert.True(StrmPathVisibilityPolicy.CanSeeFullPath(configuration, allowed));
        Assert.True(StrmPathVisibilityPolicy.ShouldMask(configuration, other));
    }

    [Fact]
    public void EmptyAllowlistSelfAndMissingIdentityAreMasked()
    {
        var configuration = new PluginConfiguration
        {
            EnableStrmPathPrivacy = true,
            StrmPathAllowedUserIds = null!
        };

        Assert.True(StrmPathVisibilityPolicy.ShouldMask(configuration, CreateUser()));
        Assert.True(StrmPathVisibilityPolicy.ShouldMask(configuration, null));
    }

    private static User CreateUser()
        => new("user", "test", "unused") { Id = Guid.NewGuid() };
}
