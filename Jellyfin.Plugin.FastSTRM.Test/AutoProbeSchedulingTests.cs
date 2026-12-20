using FastSTRM.Probing;
using Xunit;

namespace FastSTRM.Test;

public class AutoProbeSchedulingTests
{
    [Theory]
    [InlineData("RefreshLibrary", "Scan Media Library", "Library")]
    [InlineData("refreshlibrary", null, null)]
    [InlineData("custom-key", "Scan Media Library", "Library")]
    [InlineData("custom-key", "刷新媒体库", "Library")]
    public void RecognizesMediaLibraryRefreshTask(string key, string? name, string? category)
    {
        Assert.True(ProbeService.IsMediaLibraryRefreshTask(key, name, category));
    }

    [Theory]
    [InlineData("FastSTRM.IntroOutro.Fetch", "获取片头与片尾", "FastSTRM")]
    [InlineData("CleanupCollectionFolders", "Clean Up Collections", "Library")]
    [InlineData("RefreshPeople", "Refresh People", "Library")]
    [InlineData("custom-key", "Scan Media Library", "Other")]
    public void IgnoresUnrelatedScheduledTasks(string key, string? name, string? category)
    {
        Assert.False(ProbeService.IsMediaLibraryRefreshTask(key, name, category));
    }
}
