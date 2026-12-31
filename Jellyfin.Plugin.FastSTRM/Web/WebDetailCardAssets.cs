using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FastSTRM.Web;

internal static class WebDetailCardAssets
{
    private const string ScriptResourceName = "FastSTRM.Web.introOutroCard.js.br";

    private const string ExternalPlayersScriptResourceName = "FastSTRM.Web.embyLaunchPotplayer.js.br";

    private const string SeriesProbeScriptResourceName = "FastSTRM.Web.seriesProbeCard.js.br";

    private const string RatingsScriptResourceName = "FastSTRM.Web.ratingsClient.js.br";

    private static readonly Lazy<string> Script = new(ReadScript, isThreadSafe: true);

    private static readonly Lazy<string> ExternalPlayersScript = new(ReadExternalPlayersScript, isThreadSafe: true);

    private static readonly Lazy<string> SeriesProbeScript = new(ReadSeriesProbeScript, isThreadSafe: true);

    private static readonly Lazy<string> RatingsScript = new(ReadRatingsScript, isThreadSafe: true);

    private static readonly Lazy<byte[]> RatingsScriptUtf8 = new(() => Encoding.UTF8.GetBytes(RatingsScriptContent), isThreadSafe: true);

    public static string ScriptContent => Script.Value;

    public static string ExternalPlayersScriptContent => ExternalPlayersScript.Value;

    public static string SeriesProbeScriptContent => SeriesProbeScript.Value;

    public static string RatingsScriptContent => RatingsScript.Value;

    public static byte[] RatingsScriptBytes => RatingsScriptUtf8.Value;

    private static readonly Lazy<string> CardVersion = new(() => BuildVersion(ScriptContent));
    private static readonly Lazy<string> PlayerVersion = new(() => BuildVersion(ExternalPlayersScriptContent));
    private static readonly Lazy<string> SeriesProbeVersion = new(() => BuildVersion(SeriesProbeScriptContent));
    private static readonly Lazy<string> RatingsVersion = new(() => BuildVersion(RatingsScriptContent));

    public static string ScriptVersion => CardVersion.Value;
    public static string ExternalPlayersScriptVersion => PlayerVersion.Value;
    public static string SeriesProbeScriptVersion => SeriesProbeVersion.Value;
    public static string RatingsScriptVersion => RatingsVersion.Value;

    private static string BuildVersion(string content)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return typeof(WebDetailCardAssets).Assembly.GetName().Version + "-" + Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }

    private static string ReadScript()
        => ReadResource(ScriptResourceName);

    private static string ReadExternalPlayersScript()
        => ReadResource(ExternalPlayersScriptResourceName);

    private static string ReadSeriesProbeScript()
        => ReadResource(SeriesProbeScriptResourceName);

    private static string ReadRatingsScript()
        => ReadResource(RatingsScriptResourceName);

    private static string ReadResource(string resourceName)
    {
        using var stream = typeof(WebDetailCardAssets).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{resourceName}' was not found.");
        using var decompressed = new BrotliStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(
            decompressed,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
