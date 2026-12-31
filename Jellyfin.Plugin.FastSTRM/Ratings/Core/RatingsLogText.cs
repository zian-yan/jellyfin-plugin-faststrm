using System;
using System.Text;

namespace FastSTRM.Ratings.Core;

public static class RatingsLogText
{
    private const int MaxLength = 200;

    public static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "-";
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxLength) + 1);
        foreach (var ch in value)
        {
            if (builder.Length >= MaxLength)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(ch) ? ' ' : ch);
        }

        return builder.ToString();
    }
}
