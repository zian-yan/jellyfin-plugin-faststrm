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

        // Rules beyond MaxRules are skipped, not invalid. Count them separately
        // so the log message does not mislead the administrator into thinking their
        // valid rules are broken.
        var skippedRules = Math.Max(0, rules.Count - MaxRules);
        var invalidRules = 0;
        var limit = Math.Min(rules.Count, MaxRules);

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

            if (!ContainsDomain(domains, host))
            {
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

            foreach (var client in candidates)
            {
                foreach (var configuredClient in ruleClients)
                {
                    if (client.Contains(configuredClient, StringComparison.OrdinalIgnoreCase))
                    {
                        var name = string.IsNullOrWhiteSpace(rule.Name)
                            ? "(unnamed)"
                            : rule.Name.Trim();
                        var match = new AccessControlMatch(
                            rule.Id,
                            name,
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
