using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Privacy;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Xunit;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace FastSTRM.Test;

public sealed class StrmPathPrivacyResultFilterTests
{
    private const string SourceUrl = "https://host/library/Show/Season%201/episode.mkv?token=secret";

    [Fact]
    public void MvcDependencyInjectionCanUseAPublicConstructor()
    {
        var constructors = typeof(StrmPathPrivacyResultFilter).GetConstructors(
            BindingFlags.Public | BindingFlags.Instance);

        Assert.NotEmpty(constructors);
    }

    [Fact]
    public void MaskedUserGetsFileNameAndSubtitlesStayUntouched()
    {
        var strmId = Guid.NewGuid();
        var user = CreateUser();
        var items = new Dictionary<Guid, BaseItem> { [strmId] = CreateStrmItem(strmId) };
        var filter = CreateFilter(CreateConfiguration(), user, items, out var http);
        var dto = new ItemDto
        {
            Id = strmId,
            Path = "/library/Show/Season 1/episode.strm",
            MediaSources = new List<MediaSourceDto>
            {
                new()
                {
                    Id = strmId,
                    Path = SourceUrl,
                    MediaStreams = new List<MediaSourceDto>
                    {
                        new() { Path = "https://host/subtitles/episode.srt" }
                    }
                }
            },
            MediaStreams = new List<MediaSourceDto>
            {
                new() { Path = "https://other-host/subtitles/episode.srt" }
            }
        };

        var context = Execute(filter, http, new ObjectResult(dto));

        var content = Assert.IsType<ContentResult>(context.Result);
        Assert.Equal("private, no-store", http.Response.Headers.CacheControl.ToString());
        var json = JsonNode.Parse(content.Content!)!;
        Assert.Equal("episode.strm", (string)json["Path"]!);
        Assert.Equal("episode.mkv", (string)json["MediaSources"]![0]!["Path"]!);
        Assert.Equal(
            "episode.srt",
            (string)json["MediaSources"]![0]!["MediaStreams"]![0]!["Path"]!);
        Assert.Equal(
            "episode.srt",
            (string)json["MediaStreams"]![0]!["Path"]!);
    }

    [Fact]
    public void AllowlistedAdminAndDisabledFeatureAreNotRewritten()
    {
        var strmId = Guid.NewGuid();
        var items = new Dictionary<Guid, BaseItem> { [strmId] = CreateStrmItem(strmId) };
        var dto = new ItemDto { Id = strmId, Path = SourceUrl };
        var allowed = CreateUser();
        var admin = CreateUser();
        admin.SetPermission(PermissionKind.IsAdministrator, true);

        var allowlistedFilter = CreateFilter(
            CreateConfiguration(allowed.Id),
            allowed,
            items,
            out var allowlistedHttp);
        var allowlistedResult = new ObjectResult(dto);
        var allowlistedContext = Execute(allowlistedFilter, allowlistedHttp, allowlistedResult);
        Assert.Same(allowlistedResult, allowlistedContext.Result);

        var adminFilter = CreateFilter(CreateConfiguration(), admin, items, out var adminHttp);
        var adminResult = new ObjectResult(dto);
        var adminContext = Execute(adminFilter, adminHttp, adminResult);
        Assert.Same(adminResult, adminContext.Result);

        var disabledFilter = CreateFilter(
            new PluginConfiguration { EnableStrmPathPrivacy = false },
            CreateUser(),
            items,
            out var disabledHttp);
        var disabledResult = new ObjectResult(dto);
        var disabledContext = Execute(disabledFilter, disabledHttp, disabledResult);
        Assert.Same(disabledResult, disabledContext.Result);
    }

    [Fact]
    public void NonStrmItemAndNonJsonResultsAreNotRewritten()
    {
        var localId = Guid.NewGuid();
        var user = CreateUser();
        var items = new Dictionary<Guid, BaseItem>
        {
            [localId] = new Video { Id = localId, Path = "/media/movies/Local.mkv" }
        };
        var filter = CreateFilter(CreateConfiguration(), user, items, out var http);
        var result = new ObjectResult(new ItemDto
        {
            Id = localId,
            Path = "/media/movies/Local.mkv",
            MediaSources = new List<MediaSourceDto>
            {
                new() { Id = localId, Path = "https://cdn.example/Local.mkv" }
            }
        });

        var context = Execute(filter, http, result);
        Assert.Same(result, context.Result);

        var fileResult = new FileContentResult(new byte[] { 1, 2, 3 }, "application/octet-stream");
        var fileContext = Execute(filter, http, fileResult);
        Assert.Same(fileResult, fileContext.Result);
    }

    [Fact]
    public void MissingUserMasksMediaWithoutBlockingUnrelatedResults()
    {
        var id = Guid.NewGuid();
        var filter = CreateFilter(CreateConfiguration(), CreateUser(), new(), out var http);
        http.User = new ClaimsPrincipal(new ClaimsIdentity(Array.Empty<Claim>(), "TestAuth"));
        var unrelated = new ObjectResult(new { Path = "/web/index.html" });
        Assert.Same(unrelated, Execute(filter, http, unrelated).Result);

        var result = new ObjectResult(new { Items = new[] { new
        {
            Id = id, Path = "/private/episode.strm",
            MediaSources = new[] { new { Path = SourceUrl } },
            MediaStreams = new[] { new { Path = "/subtitles/episode.srt" } }
        } } });
        var content = Assert.IsType<ContentResult>(Execute(filter, http, result).Result);
        var item = JsonNode.Parse(content.Content!)!["Items"]![0]!;
        Assert.Equal("episode.strm", (string)item["Path"]!);
        Assert.Equal("episode.mkv", (string)item["MediaSources"]![0]!["Path"]!);
        Assert.Equal("episode.srt", (string)item["MediaStreams"]![0]!["Path"]!);
        Assert.Equal("private, no-store", http.Response.Headers.CacheControl.ToString());

        http.Request.RouteValues["itemId"] = id;
        var playback = new ObjectResult(new { MediaSources = new[] { new { Path = SourceUrl } } });
        var masked = Assert.IsType<ContentResult>(Execute(filter, http, playback).Result);
        Assert.DoesNotContain("token=secret", masked.Content!);
    }

    [Fact]
    public void UnknownAlternateDoesNotInheritLocalItemExemption()
    {
        var id = Guid.NewGuid();
        var filter = CreateFilter(CreateConfiguration(), CreateUser(),
            new() { [id] = new Video { Id = id, Path = "/local/movie.mkv" } }, out var http);
        var result = new ObjectResult(new { Id = id, Path = "/local/movie.mkv",
            MediaSources = new[] { new { Id = Guid.NewGuid(), Path = SourceUrl } } });
        var content = Assert.IsType<ContentResult>(Execute(filter, http, result).Result);
        var json = JsonNode.Parse(content.Content!)!;
        Assert.Equal("/local/movie.mkv", (string)json["Path"]!);
        Assert.Equal("episode.mkv", (string)json["MediaSources"]![0]!["Path"]!);
    }

    [Fact]
    public void PlaybackInfoUsesRouteItemIdWhenSourceIdIsMissing()
    {
        var strmId = Guid.NewGuid();
        var user = CreateUser();
        var items = new Dictionary<Guid, BaseItem> { [strmId] = CreateStrmItem(strmId) };
        var filter = CreateFilter(CreateConfiguration(), user, items, out var http);
        http.Request.Path = "/Items/" + strmId.ToString("N") + "/PlaybackInfo";
        var dto = new PlaybackInfoDto
        {
            MediaSources = new List<MediaSourceDto>
            {
                new() { Path = SourceUrl }
            }
        };

        var context = Execute(filter, http, new ObjectResult(dto));

        var content = Assert.IsType<ContentResult>(context.Result);
        var json = JsonNode.Parse(content.Content!)!;
        Assert.Equal("episode.mkv", (string)json["MediaSources"]![0]!["Path"]!);
    }

    [Fact]
    public void LargeObjectGraphAndJsonNodeFailClosedWhenScanBudgetExhausted()
    {
        var strmId = Guid.NewGuid();
        var user = CreateUser();
        var items = new Dictionary<Guid, BaseItem> { [strmId] = CreateStrmItem(strmId) };
        var filter = CreateFilter(CreateConfiguration(), user, items, out var http);

        var list = new List<object>(601);
        for (var i = 0; i < 600; i++)
        {
            list.Add(new { Name = "benign-" + i });
        }

        list.Add(new ItemDto
        {
            Id = strmId,
            Path = "/library/Show/Season 1/episode.strm",
            MediaSources = new List<MediaSourceDto>
            {
                new() { Id = strmId, Path = SourceUrl }
            }
        });

        var objectContext = Execute(filter, http, new ObjectResult(list));
        var objectContent = Assert.IsType<ContentResult>(objectContext.Result);
        Assert.DoesNotContain("token=secret", objectContent.Content!);
        var objectJson = JsonNode.Parse(objectContent.Content!)!.AsArray();
        Assert.Equal("episode.strm", (string)objectJson[600]!["Path"]!);
        Assert.Equal("episode.mkv", (string)objectJson[600]!["MediaSources"]![0]!["Path"]!);

        var jsonArray = new JsonArray();
        for (var i = 0; i < 600; i++)
        {
            jsonArray.Add(new JsonObject { ["Name"] = "benign-" + i });
        }

        jsonArray.Add(new JsonObject
        {
            ["Id"] = strmId.ToString("N"),
            ["Path"] = "/library/Show/Season 1/episode.strm",
            ["MediaSources"] = new JsonArray(new JsonObject
            {
                ["Id"] = strmId.ToString("N"),
                ["Path"] = SourceUrl
            })
        });

        var jsonContext = Execute(filter, http, new ObjectResult(jsonArray));
        var jsonContent = Assert.IsType<ContentResult>(jsonContext.Result);
        Assert.DoesNotContain("token=secret", jsonContent.Content!);
        var parsedArray = JsonNode.Parse(jsonContent.Content!)!.AsArray();
        Assert.Equal("episode.strm", (string)parsedArray[600]!["Path"]!);
        Assert.Equal("episode.mkv", (string)parsedArray[600]!["MediaSources"]![0]!["Path"]!);
    }

    [Fact]
    public void DictionaryAndCustomStructPathsAreRedacted()
    {
        var strmId = Guid.NewGuid();
        var user = CreateUser();
        var items = new Dictionary<Guid, BaseItem> { [strmId] = CreateStrmItem(strmId) };
        var filter = CreateFilter(CreateConfiguration(), user, items, out var http);

        var dictPayload = new Dictionary<string, object>
        {
            ["Id"] = strmId,
            ["Path"] = "/library/Show/Season 1/episode.strm",
            ["MediaSources"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["Id"] = strmId,
                    ["Path"] = SourceUrl
                }
            }
        };

        var dictContext = Execute(filter, http, new ObjectResult(dictPayload));
        var dictContent = Assert.IsType<ContentResult>(dictContext.Result);
        Assert.DoesNotContain("token=secret", dictContent.Content!);
        var dictJson = JsonNode.Parse(dictContent.Content!)!;
        Assert.Equal("episode.strm", (string)dictJson["Path"]!);
        Assert.Equal("episode.mkv", (string)dictJson["MediaSources"]![0]!["Path"]!);

        var structEnvelope = new StructEnvelope
        {
            Payload = new StructItemPayload
            {
                Id = strmId,
                Path = "/library/Show/Season 1/episode.strm",
                MediaSources = new List<MediaSourceDto>
                {
                    new() { Id = strmId, Path = SourceUrl }
                }
            }
        };

        var structContext = Execute(filter, http, new ObjectResult(structEnvelope));
        var structContent = Assert.IsType<ContentResult>(structContext.Result);
        Assert.DoesNotContain("token=secret", structContent.Content!);
        var structJson = JsonNode.Parse(structContent.Content!)!;
        Assert.Equal("episode.strm", (string)structJson["Payload"]!["Path"]!);
        Assert.Equal("episode.mkv", (string)structJson["Payload"]!["MediaSources"]![0]!["Path"]!);
    }

    private static ResultExecutingContext Execute(
        StrmPathPrivacyResultFilter filter,
        DefaultHttpContext http,
        IActionResult result)
    {
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var context = new ResultExecutingContext(
            actionContext,
            Array.Empty<IFilterMetadata>(),
            result,
            new object());

        filter.OnResultExecutionAsync(
                context,
                () => Task.FromResult(new ResultExecutedContext(
                    actionContext,
                    Array.Empty<IFilterMetadata>(),
                    context.Result,
                    new object())))
            .GetAwaiter()
            .GetResult();
        return context;
    }

    private static StrmPathPrivacyResultFilter CreateFilter(
        PluginConfiguration configuration,
        User user,
        Dictionary<Guid, BaseItem> items,
        out DefaultHttpContext http)
    {
        http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim("Jellyfin-UserId", user.Id.ToString()) },
                "TestAuth"))
        };

        var libraryManager = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        var libraryProxy = (ILibraryManager)(object)libraryManager;
        ((FakeLibraryManager)(object)libraryManager).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemById)
                && arguments is { Length: > 0 }
                && arguments[0] is Guid id
                && items.TryGetValue(id, out var item))
            {
                return item;
            }

            return null;
        };

        var userManager = DispatchProxy.Create<IUserManager, FakeUserManager>();
        var userProxy = (IUserManager)(object)userManager;
        ((FakeUserManager)(object)userManager).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(IUserManager.GetUserById)
                && arguments is { Length: > 0 }
                && arguments[0] is Guid id
                && id == user.Id)
            {
                return user;
            }

            return null;
        };

        var jsonOptions = new MvcJsonOptions();
        jsonOptions.JsonSerializerOptions.PropertyNamingPolicy = null;
        var provider = new FakeConfigurationProvider { Current = configuration };
        return new StrmPathPrivacyResultFilter(
            libraryProxy,
            userProxy,
            provider,
            Options.Create(jsonOptions));
    }

    private static PluginConfiguration CreateConfiguration(params Guid[] allowedUserIds)
        => new()
        {
            EnableStrmPathPrivacy = true,
            StrmPathAllowedUserIds = new List<Guid>(allowedUserIds)
        };

    private static User CreateUser()
        => new("user", "test", "unused") { Id = Guid.NewGuid() };

    private static Video CreateStrmItem(Guid id)
        => new() { Id = id, Path = "/library/Show/Season 1/episode.strm" };

    private sealed class FakeConfigurationProvider : IStrmPathPrivacyConfigurationProvider
    {
        public PluginConfiguration? Current { get; set; }
    }

    private sealed class ItemDto
    {
        public Guid Id { get; set; }

        public string? Path { get; set; }

        public List<MediaSourceDto>? MediaSources { get; set; }

        public List<MediaSourceDto>? MediaStreams { get; set; }
    }

    private sealed class PlaybackInfoDto
    {
        public List<MediaSourceDto>? MediaSources { get; set; }
    }

    private sealed class MediaSourceDto
    {
        public Guid? Id { get; set; }

        public string? Path { get; set; }

        public List<MediaSourceDto>? MediaStreams { get; set; }
    }

    private sealed class StructEnvelope
    {
        public StructItemPayload Payload { get; set; }
    }

    private readonly struct StructItemPayload
    {
        public Guid Id { get; init; }

        public string? Path { get; init; }

        public List<MediaSourceDto>? MediaSources { get; init; }
    }

    public class FakeLibraryManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }

    public class FakeUserManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }
}
