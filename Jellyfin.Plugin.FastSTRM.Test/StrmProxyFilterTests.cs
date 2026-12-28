using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Playback;
using FastSTRM.Probing;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public sealed class StrmProxyFilterTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForcedFailuresDoNotCallNativeAction(bool failPreflight)
    {
        using var scenario = new Scenario();
        var filter = scenario.CreateFilter(
            (_, _) => throw new HttpRequestException("upstream unavailable"),
            (_, _) => Task.FromResult(!failPreflight));

        await scenario.RunAsync(filter);

        scenario.AssertStatus(StatusCodes.Status502BadGateway);
    }

    [Fact]
    public async Task ForcedDecisionFailureDoesNotCallNativeAction()
    {
        using var scenario = new Scenario();
        var filter = scenario.CreateFilter(settings: () => throw new InvalidOperationException());

        await scenario.RunAsync(filter);

        scenario.AssertStatus(StatusCodes.Status502BadGateway);
    }

    [Fact]
    public async Task UnmarkedRequestCanStillFallBackOnConnectionError()
    {
        using var scenario = new Scenario(forced: false);
        var filter = scenario.CreateFilter((_, _) => throw new HttpRequestException());

        await scenario.RunAsync(filter);

        Assert.True(scenario.NativeCalled);
    }

    [Fact]
    public async Task ForcedRequestDoesNotBypassAuthorization()
    {
        using var scenario = new Scenario(authorized: false);

        await scenario.RunAsync(scenario.CreateFilter());

        scenario.AssertStatus(StatusCodes.Status403Forbidden);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreflightAndHeadersTimeOutWithoutNativeFallback(bool stallPreflight)
    {
        using var scenario = new Scenario();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        scenario.Http.RequestAborted = guard.Token;
        var filter = scenario.CreateFilter(
            async (_, token) =>
            {
                Assert.False(stallPreflight);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("Unreachable");
            },
            async (_, token) =>
            {
                if (stallPreflight)
                {
                    // Mirror the target check's contract of reporting failed DNS as false.
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                    catch (OperationCanceledException) { return false; }
                }

                return true;
            });

        await scenario.RunAsync(filter);

        scenario.AssertStatus(StatusCodes.Status504GatewayTimeout);
        Assert.False(guard.IsCancellationRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClientCancellationDoesNotInvokeNativeAction(bool forced)
    {
        using var scenario = new Scenario(forced);
        using var cancellation = new CancellationTokenSource();
        scenario.Http.RequestAborted = cancellation.Token;
        var filter = scenario.CreateFilter((_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Unreachable");
        });

        await scenario.RunAsync(filter);

        Assert.False(scenario.NativeCalled);
        Assert.IsType<EmptyResult>(scenario.Context.Result);
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "upstream error page")]
    [InlineData("HEAD", "upstream error page")]
    public async Task UnsatisfiableRangeKeeps416AndContentRangeWithoutBody(string method, string errorBody)
    {
        using var scenario = new Scenario();
        scenario.Http.Request.Method = method;
        scenario.Http.Request.Headers.Range = "bytes=1000-";
        var sends = 0;
        var filter = scenario.CreateFilter((request, _) =>
        {
            sends++;
            Assert.Equal(method, request.Method.Method);
            Assert.Equal("bytes=1000-", request.Headers.Range?.ToString());
            var content = new StringContent(errorBody, System.Text.Encoding.UTF8, "text/html");
            content.Headers.ContentRange = new ContentRangeHeaderValue(500);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = content });
        });

        await scenario.RunAsync(filter);
        await Assert.IsType<StrmProxyResult>(scenario.Context.Result).ExecuteResultAsync(scenario.Context);

        Assert.Equal(1, sends);
        Assert.Equal(StatusCodes.Status416RangeNotSatisfiable, scenario.Http.Response.StatusCode);
        Assert.Equal("bytes */500", scenario.Http.Response.Headers.ContentRange.ToString());
        Assert.Equal(0, scenario.Http.Response.ContentLength);
        Assert.Equal(0, scenario.Http.Response.Body.Length);
    }

    [Fact]
    public async Task Multipart206PreservesBoundaryAndBody()
    {
        using var scenario = new Scenario();
        scenario.Http.Request.Headers.Range = "bytes=0-2,5-6";
        var body = "--abc\r\nContent-Range: bytes 0-2/10\r\n\r\nABC\r\n--abc\r\nContent-Range: bytes 5-6/10\r\n\r\nFG\r\n--abc--\r\n";
        var filter = scenario.CreateFilter((request, _) =>
        {
            Assert.Equal("bytes=0-2, 5-6", request.Headers.Range?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StringContent(body) { Headers = { ContentType = MediaTypeHeaderValue.Parse("multipart/byteranges; boundary=abc") } }
            });
        });

        await scenario.RunAsync(filter);
        await Assert.IsType<StrmProxyResult>(scenario.Context.Result).ExecuteResultAsync(scenario.Context);

        Assert.Equal(StatusCodes.Status206PartialContent, scenario.Http.Response.StatusCode);
        Assert.Equal("multipart/byteranges; boundary=abc", scenario.Http.Response.ContentType);
        Assert.Equal(body, System.Text.Encoding.UTF8.GetString(scenario.Body.ToArray()));
    }

    [Fact]
    public async Task ResponseIsDisposedIfOpeningTheBodyFails()
    {
        using var scenario = new Scenario();
        var body = new FailingContent();
        var filter = scenario.CreateFilter((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));

        await scenario.RunAsync(filter);

        scenario.AssertStatus(StatusCodes.Status502BadGateway);
        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task UndispatchedResultReleasesUpstreamBodyOnAsyncDispose()
    {
        var body = new TrackingStream(new byte[] { 1, 2, 3 });
        var upstream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
        var result = new StrmProxyResult(
            upstream, body, new byte[] { 1, 2 }, NullLogger.Instance, "test", "client", "GET", "bytes=0-1", 5);

        await result.DisposeAsync();

        Assert.True(body.Disposed);
    }

    [Fact]
    public void UndispatchedResultReleasesUpstreamBodyOnDispose()
    {
        var body = new TrackingStream(new byte[] { 4, 5 });
        var upstream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
        var result = new StrmProxyResult(
            upstream, body, null, NullLogger.Instance, "test", "client", "GET", "", 5);

        result.Dispose();

        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task StreamingExecutionReleasesBodyAfterCopying()
    {
        using var scenario = new Scenario();
        scenario.Http.Request.Headers.Range = "bytes=0-2";
        var body = new TrackingStream(new byte[] { 65, 66, 67 });
        var filter = scenario.CreateFilter((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(body) { Headers = { ContentType = MediaTypeHeaderValue.Parse("video/mp4") } }
            }));

        await scenario.RunAsync(filter);
        var result = Assert.IsType<StrmProxyResult>(scenario.Context.Result);
        await result.ExecuteResultAsync(scenario.Context);

        Assert.Equal("ABC", System.Text.Encoding.UTF8.GetString(scenario.Body.ToArray()));
        Assert.True(body.Disposed);
        await result.DisposeAsync();
    }

    [Fact]
    public void RegisteredTransientFiltersShareDedicatedSkipLogThrottle()
    {
        var services = new ServiceCollection();
        services.AddSingleton(CreateStub<ILibraryManager>());
        services.AddSingleton(CreateStub<IAuthorizationContext>());
        services.AddSingleton<ILogger<RemoteSizeService>>(NullLogger<RemoteSizeService>.Instance);
        services.AddSingleton<ILogger<StrmDirectRedirectFilter>>(NullLogger<StrmDirectRedirectFilter>.Instance);

        new PluginServiceRegistrator().RegisterServices(services, null!);
        using var provider = services.BuildServiceProvider();

        var first = provider.GetRequiredService<StrmDirectRedirectFilter>();
        var second = provider.GetRequiredService<StrmDirectRedirectFilter>();

        Assert.NotSame(first, second);

        var redirectField = typeof(StrmDirectRedirectFilter).GetField("_redirectLogged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var skipField = typeof(StrmDirectRedirectFilter).GetField("_skipLogged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var firstSkip = (LogThrottle)skipField.GetValue(first)!;
        var secondSkip = (LogThrottle)skipField.GetValue(second)!;
        var redirectThrottle = (LogThrottle)redirectField.GetValue(first)!;

        Assert.Same(firstSkip, secondSkip);
        Assert.NotSame(redirectThrottle, firstSkip);
    }

    private static T CreateStub<T>() where T : class => DispatchProxy.Create<T, StubProxy>();

    private sealed class Scenario : IDisposable
    {
        private readonly string _path;
        private readonly ILibraryManager _library;
        private readonly IAuthorizationContext _auth;

        internal Scenario(bool forced = true, bool authorized = true)
        {
            var id = Guid.NewGuid();
            _path = Path.Combine(Path.GetTempPath(), $"faststrm-proxy-{id:N}.strm");
            File.WriteAllText(_path, "https://example.invalid/video.mkv");
            var item = new Video { Id = id, Path = _path, Name = "test video" };
            _library = DispatchProxy.Create<ILibraryManager, StubProxy>();
            ((StubProxy)(object)_library).Handler = (_, _) => item;
            _auth = DispatchProxy.Create<IAuthorizationContext, StubProxy>();
            ((StubProxy)(object)_auth).Handler = (_, _) => Task.FromResult(new AuthorizationInfo
            {
                IsAuthenticated = authorized,
                User = new User("test", "test", "unused") { Id = Guid.NewGuid() }
            });

            Http.Request.Method = HttpMethods.Get;
            Http.Request.Host = new HostString("jellyfin.example");
            Http.Request.QueryString = new QueryString(forced ? "?static=true&faststrm_proxy=1" : "?static=true");
            Http.Response.Body = Body;
            var controller = new ControllerActionDescriptor { ControllerName = "Videos", ActionName = "GetVideoStream" };
            Context = new ActionExecutingContext(new ActionContext(Http, new RouteData(), controller),
                Array.Empty<IFilterMetadata>(), new Dictionary<string, object?> { ["itemId"] = id }, new object());
        }

        internal DefaultHttpContext Http { get; } = new();

        internal MemoryStream Body { get; } = new();

        internal ActionExecutingContext Context { get; }

        internal bool NativeCalled { get; private set; }

        internal StrmDirectRedirectFilter CreateFilter(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null,
            Func<string, CancellationToken, Task<bool>>? preflight = null,
            Func<StrmDirectRedirect.Settings>? settings = null)
            => new(_library, _auth, null!, new LogThrottle(10, TimeSpan.FromSeconds(1)),
                NullLogger<StrmDirectRedirectFilter>.Instance,
                settings ?? (() => StrmDirectRedirect.Settings.Disabled with { Enabled = true, Proxy = true, TimeoutSeconds = 1 }),
                preflight ?? ((_, _) => Task.FromResult(true)),
                send ?? ((_, _) => throw new InvalidOperationException("Unexpected upstream request")));

        internal Task RunAsync(StrmDirectRedirectFilter filter)
            => filter.OnActionExecutionAsync(Context, () =>
            {
                NativeCalled = true;
                return Task.FromResult(new ActionExecutedContext(Context, Context.Filters, Context.Controller));
            });

        internal void AssertStatus(int expected)
        {
            Assert.False(NativeCalled);
            Assert.Equal(expected, Assert.IsType<StatusCodeResult>(Context.Result).StatusCode);
        }

        public void Dispose()
        {
            Body.Dispose();
            File.Delete(_path);
        }
    }

    public class StubProxy : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }

    private sealed class TrackingStream : MemoryStream
    {
        internal TrackingStream(byte[] data) : base(data)
        {
        }

        internal bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FailingContent : HttpContent
    {
        internal bool Disposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => Task.FromException(new IOException("could not open upstream content"));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = disposing;
            base.Dispose(disposing);
        }
    }
}
