using System;
using System.Linq;
using MediaBrowser.Controller.Entities;

namespace FastSTRM;

internal static class LogSafe
{
    public const int MaxLoggedLength = 120;

    public const int MaxDisplayedLength = 200;

    public static string Name(BaseItem item, int maxLength = MaxLoggedLength)
    {
        var name = item.Name ?? item.Path ?? string.Empty;
        if (name.Length == 0)
        {
            return "(unnamed)";
        }

        if (name.Any(char.IsControl))
        {
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (char.IsControl(chars[i]))
                {
                    chars[i] = ' ';
                }
            }

            name = new string(chars);
        }

        return name.Length <= maxLength ? name : name[..maxLength] + "…";
    }
}
