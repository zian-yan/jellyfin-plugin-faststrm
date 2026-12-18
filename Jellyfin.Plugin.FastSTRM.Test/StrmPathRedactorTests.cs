using System;
using System.IO;
using FastSTRM.Privacy;
using MediaBrowser.Controller.Entities;
using Xunit;

namespace FastSTRM.Test;

public sealed class StrmPathRedactorTests
{
    private const string ExampleUrl =
        "http://192.168.10.228:8024/smartstrm_fid/guanyaa/1979931782602408010:CACB38A50F282C75B78CCD9574AF709519FBCA7E/%E5%AA%92%E4%BD%93%E5%BA%93/%E5%9B%BD%E4%BA%A7%E5%89%A7/%E4%B8%8D%E4%B8%BA%E4%BA%BA%E7%9F%A5%E7%9A%84%E6%95%85%E4%BA%8B%20%282026%29%20%7Btmdb-292044%7D/Season%201/The%20Story%20Untold.2026.S01E01.2160p.WEB-DL.60fps.H.265.10bit.DoVi%20P5.AAC%202.0.mkv";

    private const string ExampleFileName =
        "The Story Untold.2026.S01E01.2160p.WEB-DL.60fps.H.265.10bit.DoVi P5.AAC 2.0.mkv";

    [Fact]
    public void RedactsExampleUrlToDecodedFileName()
    {
        Assert.Equal(ExampleFileName, StrmPathRedactor.RedactForStrm(ExampleUrl, null));
    }

    [Fact]
    public void DropsQueryFragmentAndDirectory()
    {
        Assert.Equal(
            "episode.mkv",
            StrmPathRedactor.RedactForStrm("https://host/a/b/episode.mkv?token=secret#part", null));
    }

    [Fact]
    public void DecodedSeparatorsAndTraversalNeverLeakDirectory()
    {
        Assert.Equal(
            "episode.mkv",
            StrmPathRedactor.RedactForStrm("https://host/a/..%2Fsecret%2Fepisode.mkv", null));
        Assert.Equal(
            StrmPathRedactor.FallbackName,
            StrmPathRedactor.RedactForStrm("https://host/a/%2e%2e", null));
    }

    [Theory]
    [InlineData("C:\\media\\Show\\episode.mkv", "episode.mkv")]
    [InlineData("\\\\server\\share\\Show\\episode.mkv", "episode.mkv")]
    [InlineData("/mnt/media/Show/episode.mkv", "episode.mkv")]
    public void RedactsLocalPathsToFileName(string path, string expected)
    {
        Assert.Equal(expected, StrmPathRedactor.RedactForStrm(path, null));
    }

    [Fact]
    public void LeavesPlainFileNameUnchanged()
    {
        Assert.Equal("episode.mkv", StrmPathRedactor.RedactForStrm("episode.mkv", null));
    }

    [Fact]
    public void UsesFallbackWhenUrlHasNoFileName()
    {
        Assert.Equal(StrmPathRedactor.FallbackName, StrmPathRedactor.RedactForStrm("https://host/a/", null));
        Assert.Equal(StrmPathRedactor.FallbackName, StrmPathRedactor.RedactForStrm("https://host", null));
    }

    [Fact]
    public void StrmDescriptorShowsTargetMediaName()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".strm");
        try
        {
            File.WriteAllText(path, "https://host/library/Season%201/episode.mkv\n");
            var item = new Video { Id = Guid.NewGuid(), Path = path };

            Assert.Equal("episode.mkv", StrmPathRedactor.RedactForStrm(path, item));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingStrmDescriptorFallsBackToItsFileName()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".strm");
        var item = new Video { Id = Guid.NewGuid(), Path = path };

        Assert.Equal(Path.GetFileName(path), StrmPathRedactor.RedactForStrm(path, item));
    }
}
