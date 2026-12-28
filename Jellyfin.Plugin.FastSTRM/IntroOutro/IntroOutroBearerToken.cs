using System;

namespace FastSTRM.IntroOutro;

internal static class IntroOutroBearerToken
{
    internal static bool TryCreate(string? apiKey, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return false;
        }

        var trimmed = apiKey.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        foreach (var c in trimmed)
        {
            if (c <= 0x20 || c >= 0x7F)
            {
                // AuthenticationHeaderValue rejects whitespace/control and non-ASCII.
                return false;
            }
        }

        token = trimmed;
        return true;
    }
}
