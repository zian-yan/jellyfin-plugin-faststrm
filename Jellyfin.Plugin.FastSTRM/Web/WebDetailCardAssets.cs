using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FastSTRM.Web;

internal static class WebDetailCardAssets
{
    private const string ScriptResourceName = "FastSTRM.Web.introOutroCard.js";

    private const string ExternalPlayersScriptResourceName = "FastSTRM.Web.embyLaunchPotplayer.js";

    private static readonly Lazy<string> Script = new(ReadScript, isThreadSafe: true);

    private static readonly Lazy<string> ExternalPlayersScript = new(ReadExternalPlayersScript, isThreadSafe: true);

    public static string ScriptContent => Script.Value;

    public static string ExternalPlayersScriptContent => ExternalPlayersScript.Value;

    internal static string ContentHash(string content)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }

    private static string ReadScript()
        => ReadResource(ScriptResourceName);

    private static string ReadExternalPlayersScript()
        => ReadResource(ExternalPlayersScriptResourceName);

    private static string ReadResource(string resourceName)
    {
        using var stream = typeof(WebDetailCardAssets).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{resourceName}' was not found.");
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
