using System;
using System.Collections.Generic;
using FastSTRM.AccessControl;
using FastSTRM.Configuration;
using Xunit;

namespace FastSTRM.Test;

public class AccessControlPolicyTests
{
    private static PluginConfiguration CreateConfiguration(params AccessControlRule[] rules)
        => new()
        {
            EnableAccessControl = true,
            AccessControlRules = new List<AccessControlRule>(rules)
        };

    private static AccessControlRule CreateRule(
        string[]? domains = null,
        string[]? clients = null,
        bool enabled = true,
        string name = "test")
        => new()
        {
            Name = name,
            Enabled = enabled,
            Domains = new List<string>(domains ?? new[] { "media.example.com" }),
            Clients = new List<string>(clients ?? new[] { "Jellyfin Web" })
        };

    [Fact]
    public void Evaluate_BlocksWhenDomainAndClientMatch()
    {
        var configuration = CreateConfiguration(CreateRule());

        var decision = AccessControlPolicy.Evaluate(
            configuration,
            "MEDIA.EXAMPLE.COM.",
            new[] { "Jellyfin Web/10.10.0" });

        Assert.True(decision.Blocked);
        Assert.NotNull(decision.Match);
        Assert.Equal("media.example.com", decision.Match!.Domain);
        Assert.Equal("Jellyfin Web/10.10.0", decision.Match.Client);
    }

    [Fact]
    public void Evaluate_RequiresBothDomainAndClient()
    {
        var configuration = CreateConfiguration(CreateRule());

        Assert.False(AccessControlPolicy.Evaluate(
            configuration,
            "other.example.com",
            new[] { "Jellyfin Web" }).Blocked);

        Assert.False(AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Infuse" }).Blocked);
    }

    [Fact]
    public void Evaluate_DoesNotMatchSubdomains()
    {
        var configuration = CreateConfiguration(CreateRule(domains: new[] { "example.com" }));

        Assert.False(AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Jellyfin Web" }).Blocked);
    }

    [Fact]
    public void Evaluate_AllowsWhenDisabledEmptyOrMissingClient()
    {
        var rule = CreateRule();
        var disabled = CreateConfiguration(rule);
        disabled.EnableAccessControl = false;
        Assert.False(AccessControlPolicy.Evaluate(disabled, "media.example.com", new[] { "Jellyfin Web" }).Blocked);

        var disabledRule = CreateConfiguration(CreateRule(enabled: false));
        Assert.False(AccessControlPolicy.Evaluate(disabledRule, "media.example.com", new[] { "Jellyfin Web" }).Blocked);

        var empty = new PluginConfiguration { EnableAccessControl = true };
        Assert.False(AccessControlPolicy.Evaluate(empty, "media.example.com", new[] { "Jellyfin Web" }).Blocked);

        var enabled = CreateConfiguration(rule);
        Assert.False(AccessControlPolicy.Evaluate(enabled, "media.example.com", Array.Empty<string>()).Blocked);
        Assert.False(AccessControlPolicy.Evaluate(enabled, null, new[] { "Jellyfin Web" }).Blocked);
    }

    [Fact]
    public void Evaluate_UsesUnionOfRulesAndSkipsInvalidRules()
    {
        var invalid = CreateRule(domains: new[] { "https://bad.example.com" }, name: "bad");
        var valid = CreateRule(
            domains: new[] { "tv.example.com" },
            clients: new[] { "Infuse" },
            name: "valid");
        var configuration = CreateConfiguration(invalid, valid);

        var decision = AccessControlPolicy.Evaluate(
            configuration,
            "tv.example.com",
            new[] { "Infuse 8" });

        Assert.True(decision.Blocked);
        Assert.Equal("valid", decision.Match!.RuleName);
        Assert.Equal(1, decision.InvalidRules);
    }

    [Fact]
    public void Evaluate_SkipsRuleWhenOnlyInvalidEntriesRemain()
    {
        var configuration = CreateConfiguration(CreateRule(
            domains: new[] { "*.example.com" },
            clients: new[] { "Jellyfin Web" }));

        var decision = AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Jellyfin Web" });

        Assert.False(decision.Blocked);
        Assert.Equal(1, decision.InvalidRules);
    }

    [Theory]
    [InlineData("Example.COM.", "example.com")]
    [InlineData("münich.example", "xn--mnich-kva.example")]
    [InlineData("jellyfin", "jellyfin")]
    [InlineData("localhost", "localhost")]
    public void TryNormalizeDomain_NormalizesValidHostnames(string input, string expected)
    {
        Assert.True(AccessControlPolicy.TryNormalizeDomain(input, out var normalized, out _));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://example.com")]
    [InlineData("example.com:8096")]
    [InlineData("example.com/path")]
    [InlineData("*.example.com")]
    [InlineData("192.168.1.10")]
    [InlineData("::1")]
    [InlineData("-bad.example.com")]
    [InlineData("bad_.example.com")]
    public void TryNormalizeDomain_RejectsInvalidHostnames(string input)
    {
        Assert.False(AccessControlPolicy.TryNormalizeDomain(input, out _, out _));
    }

    [Theory]
    [InlineData("Jellyfin Web", "Jellyfin Web")]
    [InlineData("  Infuse  ", "Infuse")]
    [InlineData("A/B (TV)", "A/B (TV)")]
    public void TryNormalizeClient_AcceptsFreeTextFragments(string input, string expected)
    {
        Assert.True(AccessControlPolicy.TryNormalizeClient(input, out var normalized, out _));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("bad\nclient")]
    [InlineData("bad\tclient")]
    public void TryNormalizeClient_RejectsInvalidFragments(string input)
    {
        Assert.False(AccessControlPolicy.TryNormalizeClient(input, out _, out _));
    }

    [Fact]
    public void Evaluate_ObservesRuntimeRuleMutationsDespiteSnapshotCache()
    {
        var configuration = CreateConfiguration();
        Assert.False(AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Jellyfin Web" }).Blocked);

        configuration.AccessControlRules.Add(CreateRule(
            domains: new[] { "media.example.com" },
            clients: new[] { "Jellyfin Web" }));
        Assert.True(AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Jellyfin Web" }).Blocked);

        configuration.AccessControlRules[0].Clients.Add("Infuse");
        Assert.True(AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Infuse 8" }).Blocked);

        configuration.AccessControlRules[0].Enabled = false;
        Assert.False(AccessControlPolicy.Evaluate(
            configuration,
            "media.example.com",
            new[] { "Jellyfin Web" }).Blocked);
    }
}
