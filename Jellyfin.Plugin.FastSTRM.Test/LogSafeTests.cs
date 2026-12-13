using FastSTRM.Common;
using Xunit;

namespace FastSTRM.Test;

public class LogSafeTests
{
    [Fact]
    public void Sanitize_ReplacesUnicodeLineSeparators()
    {
        Assert.Equal("a b c", LogSafe.Sanitize("a\u2028b\u2029c", 40));
    }

    [Fact]
    public void Sanitize_ReplacesBidiAndZeroWidthControls()
    {
        Assert.Equal("a b c d", LogSafe.Sanitize("a\u202Eb\u2066c\uFEFFd", 40));
        Assert.Equal("a b", LogSafe.Sanitize("a\u200Bb", 40));
    }

    [Fact]
    public void Sanitize_KeepsTheExistingTruncationBehaviour()
    {
        Assert.Equal(new string('x', 10) + "…", LogSafe.Sanitize(new string('x', 200), 10));
    }
}
