using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public class RemoteSizeHttpTests
{
    private const long EightMegabytes = 8L * 1024 * 1024;

    [Fact]
    public async Task RedirectsShareOnlyWithinTheSameScope()
    {
        var handler = new DelayedHandler();
        using var service = CreateService(handler);
        Task<RemoteSizeService.FinalUrlResult?> Resolve(string scope) => service.ResolveFinalUrlAsync(
            "http://127.0.0.1/movie.mkv", TimeSpan.FromSeconds(5), false, CancellationToken.None, cacheScope: scope);
        var first = Resolve("a");
        var same = Resolve("a");
        var other = Resolve("b");
        handler.Release.TrySetResult();
        Assert.NotNull(await first);
        Assert.Equal(await first, await same);
        Assert.NotNull(await other);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task PlaybackSharesProbeLookupAndCancelsOnlyItsOwnWait()
    {
        var handler = new DelayedHandler();
        using var service = CreateService(handler);
        var path = WriteStrm("http://127.0.0.1/movie.mkv\n");
        Video Item() => new() { Id = Guid.NewGuid(), Path = path, Size = 0 };
        try
        {
            var probe = service.ResolveAsync(Item(), RemoteSizeTrigger.ManualFullProbe, CancellationToken.None);
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cts = new CancellationTokenSource();
            var cancelled = service.EnsureRemoteSizeAsync(Item(), cts.Token);
            var playback = service.EnsureRemoteSizeAsync(Item(), CancellationToken.None);
            cts.Cancel();
            Assert.Null(await cancelled);
            handler.Release.TrySetResult();
            Assert.Equal(EightMegabytes, await probe);
            Assert.Equal(EightMegabytes, await playback);
            Assert.Equal(EightMegabytes, await service.EnsureRemoteSizeAsync(Item(), CancellationToken.None));
            Assert.Equal(1, handler.Count);
        }
        finally
        {
            handler.Release.TrySetResult();
            File.Delete(path);
        }
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Count);
            Started.TrySetResult();
            await Release.Task.WaitAsync(token);
            return Json(HttpStatusCode.OK, EightMegabytes);
        }
    }

    [Fact]
    public async Task Query_RefusesLoopbackTargetWhenPrivateTargetsAreDisabled()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler, allowPrivateTargets: false);

        var size = await service.QueryRemoteSizeAsync("http://127.0.0.1:8096/movie.mkv", CancellationToken.None);

        Assert.Null(size);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Query_AllowsLoopbackTargetByDefault()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler, allowPrivateTargets: true);

        var size = await service.QueryRemoteSizeAsync("http://192.168.1.5:8096/movie.mkv", CancellationToken.None);

        Assert.Equal(EightMegabytes, size);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Query_RefusesCloudMetadataEndpointEvenWhenPrivateTargetsAreAllowed()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler, allowPrivateTargets: true);

        var size = await service.QueryRemoteSizeAsync("http://169.254.169.254/latest/meta-data/", CancellationToken.None);

        Assert.Null(size);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Query_UsesHeadContentLength()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/movie.mkv", CancellationToken.None);

        Assert.Equal(EightMegabytes, size);
        Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Head, handler.Requests[0].Method);
    }

    [Fact]
    public async Task Query_RefusesAnHtmlErrorPageCarriedByA200()
    {
        var handler = new StubHandler(_ => Html(HttpStatusCode.OK, 8192));
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/movie.mkv", CancellationToken.None);

        Assert.Null(size);
    }

    [Fact]
    public async Task Query_RefusesAnHtmlErrorPageCarriedByA206()
    {
        var handler = new StubHandler(_ => Html(HttpStatusCode.PartialContent, 2, total: 8192));
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/movie.mkv", CancellationToken.None);

        Assert.Null(size);
    }

    [Fact]
    public async Task Query_FallsBackToRangedGetWhenHeadIsRejected()
    {
        var handler = new StubHandler(request => request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            : PartialContent(0, 0, EightMegabytes));
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/movie.mkv", CancellationToken.None);

        Assert.Equal(EightMegabytes, size);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("bytes=0-1", handler.Requests[1].Headers.Range?.ToString());
    }

    [Fact]
    public async Task Query_RejectsHtmlErrorPage()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, 900));
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/movie.mkv", CancellationToken.None);

        Assert.Null(size);
    }

    [Fact]
    public async Task Query_AcceptsSmallButPlausibleRemoteSize()
    {
        const long fiveHundredKilobytes = 500L * 1024L;

        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, fiveHundredKilobytes));
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/clip.mkv", CancellationToken.None);

        Assert.Equal(fiveHundredKilobytes, size);
    }

    [Fact]
    public async Task Resolve_ReusesUrlCacheAcrossItems()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);

        var first = WriteStrm("http://93.184.216.34/movie.mkv\n");
        var second = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var sizeA = await service.ResolveAsync(new Video { Path = first, Size = 0 }, RemoteSizeTrigger.ManualIncrementalProbe, CancellationToken.None);
            var sizeB = await service.ResolveAsync(new Video { Path = second, Size = 0 }, RemoteSizeTrigger.ManualFullProbe, CancellationToken.None);

            Assert.Equal(EightMegabytes, sizeA);
            Assert.Equal(EightMegabytes, sizeB);

            Assert.Single(handler.Requests);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
        }
    }

    [Fact]
    public async Task Resolve_SkipsAlreadyResolvedSmallSize()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, 500L * 1024L));
        using var service = CreateService(handler);

        var path = WriteStrm("http://93.184.216.34/clip.mkv\n");
        try
        {
            var size = await service.ResolveAsync(new Video { Path = path, Size = 500L * 1024L }, RemoteSizeTrigger.ManualIncrementalProbe, CancellationToken.None);

            Assert.Equal(500L * 1024L, size);
            Assert.Empty(handler.Requests);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Resolve_ReadsCommentPrefixedStrmFile()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);

        var path = WriteStrm("# generated by the sync script\n\nhttp://93.184.216.34/movie.mkv\n");
        try
        {
            var size = await service.ResolveAsync(new Video { Path = path, Size = 0 }, RemoteSizeTrigger.ManualIncrementalProbe, CancellationToken.None);

            Assert.Equal(EightMegabytes, size);
            Assert.Single(handler.Requests);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Resolve_IgnoresNonHttpUrlsInStrmFile()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);

        var path = WriteStrm("file:///etc/passwd\n");
        try
        {
            var size = await service.ResolveAsync(new Video { Path = path, Size = 0 }, RemoteSizeTrigger.ManualIncrementalProbe, CancellationToken.None);

            Assert.Null(size);
            Assert.Empty(handler.Requests);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Query_SurvivesCdnThatDegradesSingleByteRange()
    {
        const long total = 32_100_303_697L;
        var handler = new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            return request.Headers.Range?.ToString() == "bytes=0-1"
                ? PartialContent(0, 1, total)
                : Json(HttpStatusCode.OK, 1);
        });
        using var service = CreateService(handler);

        var size = await service.QueryRemoteSizeAsync("http://93.184.216.34/movie.mkv", CancellationToken.None);

        Assert.Equal(total, size);
        var rangedGet = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Get);
        Assert.Equal("bytes=0-1", rangedGet.Headers.Range?.ToString());
    }

    [Fact]
    public void ApplySizeToSources_NeverTriggersALookupOnItsOwn()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var item = new Video { Path = "/media/movie.strm", Size = 180 };
        var sources = new List<MediaSourceInfo> { new() { Size = 180 } };

        service.ApplySizeToSources(item, sources);

        Assert.Empty(handler.Requests);
        Assert.Equal(180, sources[0].Size);
    }

    [Fact]
    public void ApplySizeToSources_KeepsTheSourceSizeWhenRemoteSizeIsUnknown()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.iso\n");
        try
        {
            var item = new Video { Path = path, Size = new FileInfo(path).Length };
            var sources = new List<MediaSourceInfo> { new() { Size = item.Size } };

            service.ApplySizeToSources(item, sources);

            Assert.All(sources, source => Assert.Equal(item.Size, source.Size));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EnsureRemoteSize_ResolvesOnDemandAndReusesTheCache()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.iso\n");
        try
        {
            var item = new Video { Path = path, Size = new FileInfo(path).Length };

            var size = await service.EnsureRemoteSizeAsync(item, CancellationToken.None);

            Assert.Equal(EightMegabytes, size);
            Assert.Single(handler.Requests);

            var sources = new List<MediaSourceInfo> { new() { Size = item.Size } };
            service.ApplySizeToSources(item, sources);
            Assert.Equal(EightMegabytes, sources[0].Size);

            Assert.Equal(EightMegabytes, await service.EnsureRemoteSizeAsync(item, CancellationToken.None));
            Assert.Single(handler.Requests);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ClearCache_ForcesAFreshLookup()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.iso\n");
        try
        {
            await service.EnsureRemoteSizeAsync(new Video { Path = path, Size = new FileInfo(path).Length }, CancellationToken.None);
            service.ClearCache();
            await service.EnsureRemoteSizeAsync(new Video { Path = path, Size = new FileInfo(path).Length }, CancellationToken.None);

            Assert.Equal(2, handler.Requests.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EnsureRemoteSize_IgnoresTheStaleStrmLengthShortcut()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var item = new Video { Path = path, Size = 296 };

            var size = await service.EnsureRemoteSizeAsync(item, CancellationToken.None);

            Assert.Equal(EightMegabytes, size);
            Assert.Single(handler.Requests);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EnsureRemoteSize_LeavesTheStoredSizeWhenTheEndpointRejectsTheLookup()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.MethodNotAllowed, 0));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.iso\n");
        try
        {
            var item = new Video { Path = path, Size = new FileInfo(path).Length };

            var size = await service.EnsureRemoteSizeAsync(item, CancellationToken.None);

            Assert.Null(size);

            var sources = new List<MediaSourceInfo> { new() { Size = item.Size } };
            service.ApplySizeToSources(item, sources);
            Assert.Equal(item.Size, sources[0].Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EnsureRemoteSize_DoesNotRetryInsideTheFailureCooldown()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.MethodNotAllowed, 0));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.iso\n");
        try
        {
            var item = new Video { Id = Guid.NewGuid(), Path = path, Size = new FileInfo(path).Length };

            Assert.Null(await service.EnsureRemoteSizeAsync(item, CancellationToken.None));
            var requestsAfterFirstFailure = handler.Requests.Count;
            Assert.True(requestsAfterFirstFailure > 0);

            Assert.Null(await service.EnsureRemoteSizeAsync(item, CancellationToken.None));
            Assert.Equal(requestsAfterFirstFailure, handler.Requests.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EnsureRemoteSize_TheFailureCooldownIsPerItem()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.MethodNotAllowed, 0));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.iso\n");
        try
        {
            var failed = new Video { Id = Guid.NewGuid(), Path = path, Size = new FileInfo(path).Length };
            Assert.Null(await service.EnsureRemoteSizeAsync(failed, CancellationToken.None));

            var requestsAfterFirstItem = handler.Requests.Count;
            var other = new Video { Id = Guid.NewGuid(), Path = path, Size = new FileInfo(path).Length };
            Assert.Null(await service.EnsureRemoteSizeAsync(other, CancellationToken.None));

            Assert.True(handler.Requests.Count > requestsAfterFirstItem);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ApplySizeToSources_KeepsAPlausibleRemoteSize()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var item = new Video { Path = "/media/movie.strm", Size = EightMegabytes };
        var sources = new List<MediaSourceInfo> { new() { Size = 180 } };

        service.ApplySizeToSources(item, sources);

        Assert.Equal(EightMegabytes, sources[0].Size);
    }

    [Fact]
    public async Task CachedSizeOnly_PatchesDisplayValueAfterAProbe()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var item = new Video { Path = path, Size = 0 };
            await service.ResolveAsync(item, RemoteSizeTrigger.ManualIncrementalProbe, CancellationToken.None);

            var sources = new List<MediaSourceInfo> { new() { Size = 180 } };
            service.ApplySizeToSources(item, sources);

            Assert.Single(handler.Requests);
            Assert.Equal(EightMegabytes, sources[0].Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Resolve_DoesNothingForUnlistedTrigger()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var item = new Video { Path = path, Size = 0 };

            var size = await service.ResolveAsync(item, RemoteSizeTrigger.None, CancellationToken.None);

            Assert.Null(size);
            Assert.Empty(handler.Requests);
            Assert.Equal(0, item.Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(-3)]
    public async Task Resolve_DoesNothingForUndefinedTriggerValue(int raw)
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var item = new Video { Path = path, Size = 0 };

            var size = await service.ResolveAsync(item, (RemoteSizeTrigger)raw, CancellationToken.None);

            Assert.Null(size);
            Assert.Empty(handler.Requests);
            Assert.Equal(0, item.Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteSizeTrigger.ItemAdded)]
    [InlineData(RemoteSizeTrigger.PlaybackProbe)]
    [InlineData(RemoteSizeTrigger.ManualIncrementalProbe)]
    public async Task Resolve_AllowedTriggerFillsMissingSize(RemoteSizeTrigger trigger)
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var size = await service.ResolveAsync(
                new Video { Path = path, Size = 0 },
                trigger,
                CancellationToken.None);

            Assert.Equal(EightMegabytes, size);
            Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Head, handler.Requests[0].Method);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Resolve_FullProbeRefreshesAnAlreadyPlausibleSize()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, 10L * 1024 * 1024));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var item = new Video { Path = path, Size = EightMegabytes };

            var size = await service.ResolveAsync(item, RemoteSizeTrigger.ManualFullProbe, CancellationToken.None);

            Assert.Equal(10L * 1024 * 1024, size);
            Assert.Single(handler.Requests);

        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteSizeTrigger.ItemAdded)]
    [InlineData(RemoteSizeTrigger.PlaybackProbe)]
    [InlineData(RemoteSizeTrigger.ManualIncrementalProbe)]
    public async Task Resolve_NonFullTriggerNeverOverwritesAnAlreadyPlausibleSize(RemoteSizeTrigger trigger)
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, 10L * 1024 * 1024));
        using var service = CreateService(handler);
        var path = WriteStrm("http://93.184.216.34/movie.mkv\n");
        try
        {
            var item = new Video { Path = path, Size = EightMegabytes };

            var size = await service.ResolveAsync(item, trigger, CancellationToken.None);

            Assert.Null(size);
            Assert.Empty(handler.Requests);
            Assert.Equal(EightMegabytes, item.Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Diagnostics_ExplainRejectedHeadAndIgnoredRange()
    {
        var handler = new StubHandler(request => request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            : Json(HttpStatusCode.OK, 1));
        using var service = CreateService(handler);

        var (size, diagnostic) = await service.QueryRemoteSizeWithDiagnosticsAsync(
            "http://93.184.216.34/movie.mkv",
            CancellationToken.None);

        Assert.Null(size);
        Assert.Contains("405", diagnostic);
        Assert.Contains("Content-Range", diagnostic);
        Assert.Contains("Content-Length 1", diagnostic);
    }

    [Fact]
    public async Task Diagnostics_ReportTargetPolicyRejection()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler, allowPrivateTargets: false);

        var (size, diagnostic) = await service.QueryRemoteSizeWithDiagnosticsAsync(
            "http://127.0.0.1:8096/movie.mkv",
            CancellationToken.None);

        Assert.Null(size);
        Assert.Contains("allowed-target", diagnostic);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Diagnostics_ReportTheHopThatSucceeded()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, EightMegabytes));
        using var service = CreateService(handler);

        var (size, diagnostic) = await service.QueryRemoteSizeWithDiagnosticsAsync(
            "http://93.184.216.34/movie.mkv",
            CancellationToken.None);

        Assert.Equal(EightMegabytes, size);
        Assert.Equal("ok (HEAD)", diagnostic);
    }

    [Fact]
    public void DescribeTransport_NeverLeaksProxyCredentials()
    {
        var transport = RemoteSizeService.DescribeTransport();

        Assert.False(string.IsNullOrWhiteSpace(transport));
        Assert.DoesNotContain("@", transport);
        Assert.True(
            transport.StartsWith("directly", StringComparison.Ordinal)
            || transport.StartsWith("through proxy", StringComparison.Ordinal),
            transport);
    }

    [Fact]
    public async Task ResolveFinalUrl_FollowsRedirectAndReportsRangeSupport()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/origin/movie.mkv"
            ? Redirect("http://93.184.216.35/cdn/movie.mkv")
            : Media(HttpStatusCode.OK, acceptRanges: true));
        using var service = CreateService(handler);

        var result = await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/origin/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: false,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("http://93.184.216.35/cdn/movie.mkv", result!.Value.Url);
        Assert.True(result.Value.AcceptsRanges);
        Assert.True(result.Value.IsMediaContentType);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Head, request.Method));
    }

    [Fact]
    public async Task ResolveFinalUrl_RejectsRedirectToPrivateTargetWhenPrivateTargetsAreDisabled()
    {
        var handler = new StubHandler(_ => Redirect("http://192.168.1.5/movie.mkv"));
        using var service = CreateService(handler, allowPrivateTargets: false);

        var result = await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: false,
            CancellationToken.None);

        Assert.Null(result);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ResolveFinalUrl_SendsTheClientUserAgentOnEveryHop()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/origin/movie.mkv"
            ? Redirect("http://93.184.216.35/cdn/movie.mkv")
            : Media(HttpStatusCode.OK, acceptRanges: true));
        using var service = CreateService(handler);

        var result = await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/origin/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: false,
            CancellationToken.None,
            userAgent: "Conflux/2.0 (iPhone; iOS 18.1)");

        Assert.NotNull(result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(
            handler.Requests,
            request => Assert.Equal("Conflux/2.0 (iPhone; iOS 18.1)", request.Headers.UserAgent.ToString()));
    }

    [Fact]
    public async Task ResolveFinalUrl_KeepsThePluginAgentWhenNoClientUserAgentIsGiven()
    {
        var handler = new StubHandler(_ => Media(HttpStatusCode.OK, acceptRanges: true));
        using var service = CreateService(handler);

        await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: false,
            CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.Equal(string.Empty, handler.Requests[0].Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task ResolveFinalUrl_FallsBackToRangedGetWhenHeadDoesNotAdvertiseRanges()
    {
        var handler = new StubHandler(request => request.Method == HttpMethod.Head
            ? Media(HttpStatusCode.OK, acceptRanges: false)
            : PartialContent(0, 0, EightMegabytes));
        using var service = CreateService(handler);

        var result = await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: true,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Value.AcceptsRanges);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("bytes=0-1", handler.Requests[1].Headers.Range?.ToString());
    }

    [Fact]
    public async Task ResolveFinalUrl_GivesUpAfterTooManyRedirects()
    {
        var hop = 0;
        var handler = new StubHandler(_ => Redirect($"http://93.184.216.34/hop/{++hop}"));

        using var service = CreateService(handler);

        var result = await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: false,
            CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task ResolveFinalUrl_FlagsHtmlErrorPagesAsNonMedia()
    {
        var handler = new StubHandler(_ => Html(HttpStatusCode.OK, 8192));
        using var service = CreateService(handler);

        var result = await service.ResolveFinalUrlAsync(
            "http://93.184.216.34/movie.mkv",
            TimeSpan.FromSeconds(3),
            requireRange: false,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result!.Value.IsMediaContentType);
    }

    [Fact]
    public async Task PublishUrl_CachesOnlyForSameUserDeviceAndAgent()
    {
        var handler = new StubHandler(_ => Media(HttpStatusCode.OK, true));
        using var service = CreateService(handler);
        var user = Guid.NewGuid();
        Task<RemoteSizeService.FinalUrlResult?> Resolve(Guid id, string device = "a", string agent = "player")
            => service.ResolvePublishUrlAsync("http://192.168.1.5/video.mkv", id, device,
                TimeSpan.FromSeconds(2), CancellationToken.None, agent);

        Assert.Equal(TimeSpan.FromSeconds(60), RemoteSizeService.PublishUrlTtl);
        Assert.NotNull(await Resolve(user));
        Assert.NotNull(await Resolve(user));
        Assert.Single(handler.Requests);
        await Resolve(Guid.NewGuid());
        await Resolve(user, "b");
        await Resolve(user, agent: "other");
        await Resolve(Guid.Empty);
        await Resolve(Guid.Empty);
        Assert.Equal(6, handler.Requests.Count);
        await Resolve(user, "");
        await Resolve(user, " ");
        await Resolve(user, "");
        Assert.Equal(9, handler.Requests.Count);
    }

    [Fact]
    public async Task FinalUrlFailure_IsScopedAndClearedWithCache()
    {
        var handler = new StubHandler(_ => Media(HttpStatusCode.NotFound, false));
        using var service = CreateService(handler);
        Task<RemoteSizeService.FinalUrlResult?> Resolve(string? scope)
            => service.ResolveFinalUrlAsync("http://192.168.1.5/video.mkv", TimeSpan.FromSeconds(2),
                false, CancellationToken.None, cacheScope: scope);

        Assert.Null(await Resolve("a"));
        Assert.Null(await Resolve("a"));
        Assert.Single(handler.Requests);
        await Resolve("b");
        await Resolve(null);
        await Resolve(null);
        Assert.Equal(4, handler.Requests.Count);
        service.ClearCache();
        await Resolve("a");
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task ResolveFinalUrl_ReusesTheCachedResult()
    {
        var handler = new StubHandler(_ => Media(HttpStatusCode.OK, acceptRanges: true));
        using var service = CreateService(handler);
        var url = "http://93.184.216.34/movie.mkv";

        var first = await service.ResolveFinalUrlAsync(url, TimeSpan.FromSeconds(3), false, CancellationToken.None, cacheScope: "server-a/user-a");
        var second = await service.ResolveFinalUrlAsync(url, TimeSpan.FromSeconds(3), false, CancellationToken.None, cacheScope: "server-a/user-a");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first!.Value.Url, second!.Value.Url);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ResolveFinalUrl_DoesNotShareAnIdentityBoundResult()
    {
        var handler = new StubHandler(_ => Media(HttpStatusCode.OK, acceptRanges: true));
        using var service = CreateService(handler);
        var url = "http://93.184.216.34/movie.mkv";

        await service.ResolveFinalUrlAsync(url, TimeSpan.FromSeconds(3), false, CancellationToken.None, cacheScope: "server-a/user-a");
        await service.ResolveFinalUrlAsync(url, TimeSpan.FromSeconds(3), false, CancellationToken.None, cacheScope: "server-a/user-b");
        await service.ResolveFinalUrlAsync(url, TimeSpan.FromSeconds(3), false, CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Query_RefusesARedirectToANonHttpScheme()
    {
        var handler = new StubHandler(_ => Redirect("file:///etc/passwd"));
        using var service = CreateService(handler);

        var (size, diagnostic) = await service.QueryRemoteSizeWithDiagnosticsAsync(
            "http://8.8.8.8/movie.mkv",
            CancellationToken.None);

        Assert.Null(size);
        Assert.Contains("non-http(s)", diagnostic, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    private static RemoteSizeService CreateService(HttpMessageHandler handler, bool allowPrivateTargets = true)
        => new(null!, NullLogger<RemoteSizeService>.Instance, handler, allowPrivateTargets);

    private static string WriteStrm(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"faststrm-{Guid.NewGuid():N}.strm");
        File.WriteAllText(path, content);
        return path;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, long contentLength)
    {
        var content = new StringContent(string.Empty);
        content.Headers.ContentLength = contentLength;
        return new HttpResponseMessage(status) { Content = content };
    }

    private static HttpResponseMessage PartialContent(long from, long to, long total)
    {
        var content = new ByteArrayContent(new byte[] { 0 });
        content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, total);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }

    private static HttpResponseMessage Html(HttpStatusCode status, long contentLength, long? total = null)
    {
        var content = new StringContent("<html><body>error</body></html>", System.Text.Encoding.UTF8, "text/html");
        content.Headers.ContentLength = contentLength;
        if (total is long rangeTotal)
        {
            content.Headers.ContentRange = new ContentRangeHeaderValue(0, contentLength - 1, rangeTotal);
        }

        return new HttpResponseMessage(status) { Content = content };
    }

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private static HttpResponseMessage Media(HttpStatusCode status, bool acceptRanges)
    {
        var content = new ByteArrayContent(new byte[] { 0 });
        content.Headers.ContentType = new MediaTypeHeaderValue("video/x-matroska");
        content.Headers.ContentLength = 1;

        var response = new HttpResponseMessage(status) { Content = content };
        if (acceptRanges)
        {
            response.Headers.TryAddWithoutValidation("Accept-Ranges", "bytes");
        }

        return response;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }
}
