using System;
using System.IO;
using System.Text;

namespace FastSTRM.Web;

internal static class WebDetailCardAssets
{
    private const string ScriptResourceName = "FastSTRM.Web.introOutroCard.js";

    private static readonly Lazy<string> Script = new(ReadScript, isThreadSafe: true);

    public static string ScriptContent => Script.Value;

    private static string ReadScript()
    {
        using var stream = typeof(WebDetailCardAssets).Assembly.GetManifestResourceStream(ScriptResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{ScriptResourceName}' was not found.");
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
