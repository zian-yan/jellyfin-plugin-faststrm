using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.IntroOutro;
using FastSTRM.Probing;
using FastSTRM.Probing.Iso;
using Xunit;

namespace FastSTRM.Test;

public sealed class ResourceBoundaryTests
{
    [Fact]
    public void StrmReadingPreservesBomCommentsAndSignedQuery()
    {
        var path = Write("\uFEFF# first\r\n\r\n  https://example.invalid/movie.mkv?token=sentinel-value  \n");
        try
        {
            Assert.True(StrmItem.TryReadRemoteUrl(path, out var url));
            Assert.Equal("https://example.invalid/movie.mkv?token=sentinel-value", url);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void StrmReadingStopsBeforeAnUnboundedCommentLine()
    {
        var path = Write("#" + new string('x', 200_000) + "\nhttps://example.invalid/movie.mkv\n");
        try
        {
            Assert.False(StrmItem.TryReadRemoteUrl(path, out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IsoBudgetIsSharedAcrossRetriesAndRejectsOverspending()
    {
        var budget = new IsoProbeBudget(10, 2);
        budget.ReserveRequest();
        budget.ReserveRequest();
        Assert.Throws<IsoProbeException>(budget.ReserveRequest);

        budget.RecordRead(6);
        Assert.Equal(4, budget.LimitRead(1024));
        Assert.Throws<IsoProbeException>(() => budget.RecordRead(5));
        Assert.Equal(6, budget.BytesRead);
        Assert.Equal(2, budget.RequestCount);
    }

    [Fact]
    public void FailureMemoRemainsBoundedUnderConcurrentWrites()
    {
        const int capacity = 64;
        var memo = new RemoteSizeService.FailureMemo<int>();

        Parallel.For(0, 8, worker =>
        {
            var keyBase = worker * 1_000;
            for (var index = 0; index < 1_000; index++)
            {
                var key = keyBase + index;
                memo.Remember(key, capacity);
                Assert.True(memo.Count <= capacity);
                if ((index & 7) == 0)
                {
                    _ = memo.IsRecent(key, TimeSpan.FromMinutes(1));
                }

                if ((index & 15) == 0)
                {
                    _ = memo.Remove(key);
                }
            }
        });

        Assert.True(memo.Count <= capacity);

        memo.Remember(999_999, capacity);
        Assert.True(memo.IsRecent(999_999, TimeSpan.FromMinutes(1)));
        Assert.True(memo.Count <= capacity);
    }

    [Fact]
    public async Task IntroResponseBodyIsBoundedAfterDecompression()
    {
        var handler = new StaticHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(new string('x', 2 * 1024 * 1024 + 10)))
            };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return response;
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var transport = new IntroOutroHttpTransport(client, TimeSpan.Zero);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            transport.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/v1"), CancellationToken.None));
    }

    [Fact]
    public async Task Intro429RetainsOnlyABoundedPrefix()
    {
        var handler = new StaticHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(new string('x', 40_000)))
        });
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var transport = new IntroOutroHttpTransport(client, TimeSpan.Zero);

        using var response = await transport.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/v1"),
            CancellationToken.None);

        Assert.Equal(16 * 1024, response.Content.Headers.ContentLength);
    }

    [Fact]
    public void SharedLogThrottleSuppressesRepeatedCategoryWithinWindow()
    {
        var throttle = new LogThrottle(2, TimeSpan.FromMinutes(1));
        Assert.True(throttle.Mark("category"));
        Assert.False(throttle.Mark("category"));
        Assert.True(throttle.Mark("other"));
    }

    [Fact]
    public void LogThrottleEvictsOldestWhenAtCapacityAndAllowsAfterExpiry()
    {
        var throttle = new LogThrottle(2, TimeSpan.FromMilliseconds(50));
        Assert.True(throttle.Mark("a"));
        Assert.True(throttle.Mark("b"));
        Assert.False(throttle.Mark("a"));
        Assert.True(throttle.Mark("c"));
        // "a" was the oldest entry when "c" arrived, so it was evicted.
        Assert.True(throttle.Mark("a"));
        Assert.False(throttle.Mark("c"));

        Thread.Sleep(80);
        Assert.True(throttle.Mark("c"));
    }

    private static string Write(string value)
    {
        var path = Path.Combine(Path.GetTempPath(), "faststrm-resource-" + Guid.NewGuid().ToString("N") + ".strm");
        File.WriteAllText(path, value, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private sealed class StaticHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _factory;

        internal StaticHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) => _factory = factory;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_factory(request));
    }
}
