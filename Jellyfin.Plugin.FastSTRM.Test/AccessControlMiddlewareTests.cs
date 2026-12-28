using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FastSTRM.AccessControl;
using FastSTRM.Common;
using FastSTRM.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public class AccessControlMiddlewareTests
{
    private sealed class Provider : IAccessControlConfigurationProvider
    {
        public PluginConfiguration? Current { get; set; }
    }

    private static PluginConfiguration EnabledConfiguration()
        => new()
        {
            EnableAccessControl = true,
            AccessControlRules = new List<AccessControlRule>
            {
                new()
                {
                    Name = "block web",
                    Domains = new List<string> { "media.example.com" },
                    Clients = new List<string> { "Jellyfin Web" }
                }
            }
        };

    private static (AccessControlMiddleware Middleware, Provider Provider, int[] Calls) CreateMiddleware(
        PluginConfiguration? configuration,
        HttpContext context)
    {
        var provider = new Provider { Current = configuration };
        var calls = new int[1];
        var middleware = new AccessControlMiddleware(
            _ =>
            {
                calls[0]++;
                return Task.CompletedTask;
            },
            NullLogger<AccessControlMiddleware>.Instance,
            new LogThrottle(64, TimeSpan.FromMinutes(1)),
            provider);
        return (middleware, provider, calls);
    }

    private static DefaultHttpContext CreateContext(string host, string? client = null, string? authorization = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);
        context.Response.Body = new MemoryStream();
        if (client is not null)
        {
            context.Request.Headers["X-Emby-Client"] = client;
        }
        if (authorization is not null)
        {
            context.Request.Headers["Authorization"] = authorization;
        }
        return context;
    }

    private static string ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8, leaveOpen: true);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task InvokeAsync_BlocksMatchingRequestWithoutCallingNext()
    {
        var context = CreateContext("media.example.com:8096", client: "Jellyfin Web/10.10");
        var (middleware, _, calls) = CreateMiddleware(EnabledConfiguration(), context);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal(0, calls[0]);
        Assert.Equal("no-store", context.Response.Headers["Cache-Control"].ToString());
        Assert.False(context.Response.Headers.ContainsKey("Set-Cookie"));
        var body = ReadBody(context);
        Assert.Contains("faststrm.access_denied", body);
        Assert.Contains("Access denied", body);
    }

    [Fact]
    public async Task InvokeAsync_UsesAuthorizationClientAndChineseMessage()
    {
        var context = CreateContext(
            "media.example.com",
            authorization: "MediaBrowser Client=\"Jellyfin Web\", Token=\"secret-token\"");
        context.Request.Headers.AcceptLanguage = "zh-CN,zh;q=0.9";
        var (middleware, _, calls) = CreateMiddleware(EnabledConfiguration(), context);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal(0, calls[0]);
        Assert.Contains("访问被拒绝", ReadBody(context));
    }

    [Fact]
    public async Task InvokeAsync_MatchesUserAgentWhenClientHeaderIsAbsent()
    {
        var context = CreateContext("media.example.com");
        context.Request.Headers["User-Agent"] = "Infuse/8.0";
        var configuration = EnabledConfiguration();
        configuration.AccessControlRules[0].Clients = new List<string> { "infuse" };
        var (middleware, _, calls) = CreateMiddleware(configuration, context);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Equal(0, calls[0]);
    }

    [Fact]
    public async Task InvokeAsync_PassesThroughWhenRuleDoesNotMatch()
    {
        var context = CreateContext("other.example.com", client: "Jellyfin Web");
        var (middleware, _, calls) = CreateMiddleware(EnabledConfiguration(), context);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, calls[0]);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(string.Empty, ReadBody(context));
    }

    [Fact]
    public async Task InvokeAsync_PassesThroughWithoutClientOrWhenDisabled()
    {
        var noClient = CreateContext("media.example.com");
        var (middleware, _, calls) = CreateMiddleware(EnabledConfiguration(), noClient);
        await middleware.InvokeAsync(noClient);
        Assert.Equal(1, calls[0]);

        var disabled = EnabledConfiguration();
        disabled.EnableAccessControl = false;
        var disabledContext = CreateContext("media.example.com", client: "Jellyfin Web");
        var (disabledMiddleware, _, disabledCalls) = CreateMiddleware(disabled, disabledContext);
        await disabledMiddleware.InvokeAsync(disabledContext);
        Assert.Equal(1, disabledCalls[0]);
    }

    [Fact]
    public async Task InvokeAsync_ReadsConfigurationForEveryRequest()
    {
        var first = CreateContext("media.example.com", client: "Jellyfin Web");
        var (middleware, provider, calls) = CreateMiddleware(null, first);

        await middleware.InvokeAsync(first);
        Assert.Equal(1, calls[0]);

        provider.Current = EnabledConfiguration();
        var second = CreateContext("media.example.com", client: "Jellyfin Web");
        await middleware.InvokeAsync(second);
        Assert.Equal(StatusCodes.Status403Forbidden, second.Response.StatusCode);
        Assert.Equal(1, calls[0]);
    }

    [Theory]
    [InlineData("en-US,en;q=0.9,zh;q=0.8", false)]
    [InlineData("en-US;q=0.5,zh-CN;q=0.9", true)]
    [InlineData("zh-CN;q=0,en;q=0.5", false)]
    [InlineData("fr;q=0.9,zh;q=0.8", false)]
    [InlineData("fr;q=0.5,zh;q=0.8", true)]
    public async Task InvokeAsync_RespectsAcceptLanguageQualityWeights(string acceptLanguage, bool expectChinese)
    {
        var context = CreateContext("media.example.com", client: "Jellyfin Web");
        context.Request.Headers.AcceptLanguage = acceptLanguage;
        var (middleware, _, _) = CreateMiddleware(EnabledConfiguration(), context);

        await middleware.InvokeAsync(context);

        var body = ReadBody(context);
        if (expectChinese)
        {
            Assert.Contains("访问被拒绝", body);
        }
        else
        {
            Assert.Contains("Access denied", body);
        }
    }

    [Fact]
    public async Task InvokeAsync_UsesConfiguredClientForThrottleKey()
    {
        var context = CreateContext("media.example.com", client: "Jellyfin Web/Unique-Session-" + Guid.NewGuid().ToString("N"));
        var (middleware, _, _) = CreateMiddleware(EnabledConfiguration(), context);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }
}
