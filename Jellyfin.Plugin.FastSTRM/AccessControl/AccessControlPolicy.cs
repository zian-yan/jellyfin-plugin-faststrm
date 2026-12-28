using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using FastSTRM.Configuration;

namespace FastSTRM.AccessControl;

internal sealed record AccessControlMatch(
    Guid RuleId,
    string RuleName,
    string Domain,
    string Client,
    string ConfiguredClient);

internal readonly record struct AccessControlDecision(
    bool Blocked,
    AccessControlMatch? Match,
    int InvalidRules,
    int SkippedRules)
{
    internal static AccessControlDecision Allowed(int invalidRules = 0, int skippedRules = 0)
        => new(false, null, invalidRules, skippedRules);
}

internal static class AccessControlPolicy
{
    internal const int MaxRules = 100;

    internal const int MaxDomainsPerRule = 50;

    internal const int MaxClientsPerRule = 50;

    internal const int MaxRuleNameLength = 64;

    internal const int MinClientLength = 2;

    internal const int MaxClientLength = 128;

    internal const int MaxDomainLength = 253;

    private static readonly object CacheGate = new();
    private static CompiledSnapshot? _cached;

    internal static AccessControlDecision Evaluate(
        PluginConfiguration? configuration,
        string? requestHost,
        IReadOnlyList<string>? clients)
    {
        if (configuration?.EnableAccessControl != true)
        {
            return AccessControlDecision.Allowed();
        }

        var rules = configuration.AccessControlRules;
        if (rules is null || rules.Count == 0)
        {
            return AccessControlDecision.Allowed();
        }

        if (!TryNormalizeDomain(requestHost, out var host, out _))
        {
            return AccessControlDecision.Allowed();
        }

        var candidates = new List<string>();
        if (clients is not null)
        {
            foreach (var client in clients)
            {
                if (!string.IsNullOrWhiteSpace(client))
                {
                    candidates.Add(client.Trim());
                }
            }
        }

        if (candidates.Count == 0)
        {
            return AccessControlDecision.Allowed();
        }

        var snapshot = GetSnapshot(rules);
        var skippedRules = snapshot.SkippedRules;
        var invalidRules = snapshot.InvalidRules;
        var limit = snapshot.Rules.Length;

        for (var i = 0; i < limit; i++)
        {
            var rule = snapshot.Rules[i];
            if (rule.Domains.Count == 0 || rule.Clients.Count == 0)
            {
                invalidRules++;
                continue;
            }

            if (!ContainsDomain(rule.Domains, host))
            {
                continue;
            }

            foreach (var client in candidates)
            {
                foreach (var configuredClient in rule.Clients)
                {
                    if (client.Contains(configuredClient, StringComparison.OrdinalIgnoreCase))
                    {
                        var match = new AccessControlMatch(
                            rule.Id,
                            rule.Name,
                            host,
                            client,
                            configuredClient);
                        return new AccessControlDecision(true, match, invalidRules, skippedRules);
                    }
                }
            }
        }

        return AccessControlDecision.Allowed(invalidRules, skippedRules);
    }

    private static CompiledSnapshot GetSnapshot(List<AccessControlRule> rules)
    {
        var signature = BuildSignature(rules);

        lock (CacheGate)
        {
            var cached = _cached;
            if (cached is not null && cached.Signature == signature)
            {
                return cached;
            }

            var built = Compile(rules, signature);
            _cached = built;
            return built;
        }
    }

    private static string BuildSignature(List<AccessControlRule> rules)
    {
        var builder = new System.Text.StringBuilder();
        var count = Math.Min(rules.Count, MaxRules + 1);
        builder.Append(rules.Count).Append('|');
        for (var i = 0; i < count; i++)
        {
            var rule = rules[i];
            if (rule is null)
            {
                builder.Append("<null>|");
                continue;
            }

            builder.Append(rule.Id.ToString("N")).Append('|')
                .Append(rule.Enabled ? '1' : '0').Append('|')
                .Append(rule.Name ?? string.Empty).Append('|');

            if (rule.Domains is not null)
            {
                foreach (var domain in rule.Domains)
                {
                    builder.Append(domain ?? string.Empty).Append('\u001f');
                }
            }

            builder.Append('|');
            if (rule.Clients is not null)
            {
                foreach (var client in rule.Clients)
                {
                    builder.Append(client ?? string.Empty).Append('\u001f');
                }
            }

            builder.Append('\u001e');
        }

        return builder.ToString();
    }

    private static CompiledSnapshot Compile(List<AccessControlRule> rules, string signature)
    {
        // Rules beyond MaxRules are skipped, not invalid. Count them separately
        // so the log message does not mislead the administrator into thinking their
        // valid rules are broken.
        var skippedRules = Math.Max(0, rules.Count - MaxRules);
        var invalidRules = 0;
        var limit = Math.Min(rules.Count, MaxRules);
        var compiled = new List<CompiledRule>(limit);

        for (var i = 0; i < limit; i++)
        {
            var rule = rules[i];
            if (rule is null)
            {
                invalidRules++;
                continue;
            }

            if (!rule.Enabled)
            {
                continue;
            }

            var domains = NormalizeDomains(rule.Domains, out var domainsOverflow);
            if (domainsOverflow)
            {
                invalidRules++;
            }

            if (domains.Count == 0)
            {
                invalidRules++;
                continue;
            }

            var ruleClients = NormalizeClients(rule.Clients, out var clientsOverflow);
            if (clientsOverflow)
            {
                invalidRules++;
            }

            if (ruleClients.Count == 0)
            {
                invalidRules++;
                continue;
            }

            var name = string.IsNullOrWhiteSpace(rule.Name)
                ? "(unnamed)"
                : rule.Name.Trim();
            compiled.Add(new CompiledRule(rule.Id, name, domains, ruleClients));
        }

        return new CompiledSnapshot(signature, compiled.ToArray(), invalidRules, skippedRules);
    }

    private sealed record CompiledRule(
        Guid Id,
        string Name,
        List<string> Domains,
        List<string> Clients);

    private sealed record CompiledSnapshot(
        string Signature,
        CompiledRule[] Rules,
        int InvalidRules,
        int SkippedRules);

    internal static bool TryNormalizeDomain(string? value, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "empty";
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.EndsWith('.'))
        {
            trimmed = trimmed[..^1];
        }

        if (trimmed.Length == 0)
        {
            error = "empty";
            return false;
        }

        if (trimmed.Length > MaxDomainLength)
        {
            error = "too-long";
            return false;
        }

        foreach (var c in trimmed)
        {
            if (char.IsControl(c)
                || char.IsWhiteSpace(c)
                || c is '/' or '\\' or ':' or '*' or '?' or '#' or '@' or '[' or ']')
            {
                error = "invalid-character";
                return false;
            }
        }

        string ascii;
        try
        {
            ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(trimmed);
        }
        catch (ArgumentException)
        {
            error = "invalid";
            return false;
        }

        ascii = ascii.ToLowerInvariant();
        if (ascii.Length > MaxDomainLength)
        {
            error = "too-long";
            return false;
        }

        if (IPAddress.TryParse(ascii, out _))
        {
            error = "ip-address";
            return false;
        }

        var labels = ascii.Split('.');
        foreach (var label in labels)
        {
            if (label.Length == 0 || label.Length > 63)
            {
                error = "invalid-label";
                return false;
            }

            if (label[0] == '-' || label[^1] == '-')
            {
                error = "invalid-label";
                return false;
            }

            foreach (var c in label)
            {
                if (!(c is >= 'a' and <= 'z')
                    && !(c is >= '0' and <= '9')
                    && c != '-')
                {
                    error = "invalid-character";
                    return false;
                }
            }
        }

        normalized = ascii;
        return true;
    }

    internal static bool TryNormalizeClient(string? value, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "empty";
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < MinClientLength)
        {
            error = "too-short";
            return false;
        }

        if (trimmed.Length > MaxClientLength)
        {
            error = "too-long";
            return false;
        }

        foreach (var c in trimmed)
        {
            if (char.IsControl(c) || c is '\u2028' or '\u2029')
            {
                error = "invalid-character";
                return false;
            }
        }

        normalized = trimmed;
        return true;
    }

    private static List<string> NormalizeDomains(List<string>? values, out bool overflow)
    {
        var result = new List<string>();
        overflow = false;

        if (values is null)
        {
            return result;
        }

        foreach (var value in values)
        {
            if (result.Count >= MaxDomainsPerRule)
            {
                overflow = true;
                break;
            }

            if (TryNormalizeDomain(value, out var normalized, out _)
                && !result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    private static List<string> NormalizeClients(List<string>? values, out bool overflow)
    {
        var result = new List<string>();
        overflow = false;

        if (values is null)
        {
            return result;
        }

        foreach (var value in values)
        {
            if (result.Count >= MaxClientsPerRule)
            {
                overflow = true;
                break;
            }

            if (TryNormalizeClient(value, out var normalized, out _)
                && !result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    private static bool ContainsDomain(List<string> domains, string host)
    {
        foreach (var domain in domains)
        {
            if (string.Equals(domain, host, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
