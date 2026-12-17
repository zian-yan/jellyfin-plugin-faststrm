using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace FastSTRM.AccessControl;

internal static class ClientIdentity
{
    private const string ClientHeader = "X-Emby-Client";

    private const string UserAgentHeader = "User-Agent";

    private static readonly string[] AuthorizationHeaders =
    {
        "Authorization",
        "X-Emby-Authorization",
        "X-MediaBrowser-Authorization"
    };

    private static readonly Regex ClientParameter = new(
        "(?:^|[,\\s])Client\\s*=\\s*(?:\"((?:[^\"\\\\]|\\\\.)*)\"|([^,]*))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static IReadOnlyList<string> Collect(IHeaderDictionary headers)
    {
        var result = new List<string>();

        AddValues(headers, ClientHeader, result, parseAuthorization: false);
        foreach (var header in AuthorizationHeaders)
        {
            AddValues(headers, header, result, parseAuthorization: true);
        }

        AddValues(headers, UserAgentHeader, result, parseAuthorization: false);
        return result;
    }

    private static void AddValues(
        IHeaderDictionary headers,
        string name,
        List<string> result,
        bool parseAuthorization)
    {
        if (!headers.TryGetValue(name, out var values))
        {
            return;
        }

        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (!parseAuthorization)
            {
                AddCandidate(result, raw);
                continue;
            }

            foreach (Match match in ClientParameter.Matches(raw))
            {
                var value = match.Groups[1].Success
                    ? Unescape(match.Groups[1].Value)
                    : match.Groups[2].Value.Trim();
                AddCandidate(result, value);
            }
        }
    }

    private static void AddCandidate(List<string> result, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var candidate = value.Trim();
        if (!result.Contains(candidate, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(candidate);
        }
    }

    private static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                i++;
                builder.Append(value[i]);
                continue;
            }

            builder.Append(value[i]);
        }

        return builder.ToString();
    }
}
