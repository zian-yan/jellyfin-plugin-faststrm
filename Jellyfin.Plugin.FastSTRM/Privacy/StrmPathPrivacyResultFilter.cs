using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FastSTRM.Playback;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace FastSTRM.Privacy;

internal sealed class StrmPathPrivacyResultFilter : IAsyncResultFilter
{
    private const string DefaultJsonContentType = "application/json; charset=utf-8";

    private readonly ILibraryManager _libraryManager;

    private readonly IUserManager _userManager;

    private readonly IStrmPathPrivacyConfigurationProvider _configuration;

    private readonly JsonSerializerOptions _jsonOptions;

    public StrmPathPrivacyResultFilter(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IStrmPathPrivacyConfigurationProvider configuration,
        IOptions<MvcJsonOptions> jsonOptions)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _configuration = configuration;
        _jsonOptions = jsonOptions.Value.JsonSerializerOptions;
    }

    public async Task OnResultExecutionAsync(
        ResultExecutingContext context,
        ResultExecutionDelegate next)
    {
        Rewrite(context);
        await next().ConfigureAwait(false);
    }

    private void Rewrite(ResultExecutingContext context)
    {
        var configuration = _configuration.Current;
        if (configuration?.EnableStrmPathPrivacy != true)
        {
            return;
        }

        var result = context.Result;
        object? value;
        string? contentType;
        int? statusCode;
        Type? declaredType;

        switch (result)
        {
            case ObjectResult objectResult when objectResult.Value is not null and not IActionResult and not Stream:
                value = objectResult.Value;
                declaredType = objectResult.DeclaredType;
                statusCode = objectResult.StatusCode;
                contentType = objectResult.ContentTypes.Count > 0
                    ? objectResult.ContentTypes[0]
                    : null;
                break;
            case JsonResult jsonResult when jsonResult.Value is not null and not IActionResult and not Stream:
                value = jsonResult.Value;
                declaredType = null;
                statusCode = jsonResult.StatusCode;
                contentType = jsonResult.ContentType;
                break;
            default:
                return;
        }

        var httpContext = context.HttpContext;
        var user = PlaybackAccess.ResolveUser(httpContext, _userManager);
        if (StrmPathVisibilityPolicy.CanSeeFullPath(configuration, user))
        {
            return;
        }

        if (!MayContainMediaPaths(value, declaredType ?? value.GetType()))
        {
            return;
        }

        var node = JsonSerializer.SerializeToNode(value, declaredType ?? value.GetType(), _jsonOptions);
        if (node is null)
        {
            return;
        }

        var redactor = new StrmPathJsonRedactor(
            itemId => PlaybackAccess.GetAuthorizedItem(_libraryManager, itemId, user));
        if (!redactor.Redact(node, TryGetRequestItemId(httpContext)))
        {
            return;
        }

        httpContext.Response.Headers.CacheControl = "private, no-store";
        context.Result = new ContentResult
        {
            Content = node.ToJsonString(_jsonOptions),
            ContentType = string.IsNullOrWhiteSpace(contentType) ? DefaultJsonContentType : contentType,
            StatusCode = statusCode ?? httpContext.Response.StatusCode
        };
    }

    private static bool MayContainMediaPaths(object value, Type type)
    {
        if (type == typeof(string) || type.IsPrimitive || type.IsEnum || type == typeof(decimal))
        {
            return false;
        }

        var scan = new StructureScan();
        var remaining = MaxScanNodes;
        return MayContainMediaPaths(value, type, scan, ref remaining);
    }

    private static bool MayContainMediaPaths(
        object? value,
        Type? type,
        StructureScan scan,
        ref int remaining)
    {
        if (value is null || remaining <= 0)
        {
            return false;
        }

        remaining--;
        if (value is string or bool || value.GetType().IsPrimitive || value.GetType().IsEnum || value is Guid or DateTime or DateTimeOffset or TimeSpan or decimal)
        {
            return false;
        }

        if (scan.Contains(value))
        {
            return false;
        }

        if (value is System.Collections.IEnumerable enumerable)
        {
            if (value is JsonNode jsonNode)
            {
                return JsonMayContainMediaPaths(jsonNode, ref remaining);
            }

            scan.Add(value);
            foreach (var item in enumerable)
            {
                if (item is not null && MayContainMediaPaths(item, item.GetType(), scan, ref remaining))
                {
                    return true;
                }
            }

            return false;
        }

        scan.Add(value);
        foreach (var property in value.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (property.Name.Equals("Path", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("MediaSources", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("MediaStreams", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!property.PropertyType.IsValueType
                && property.PropertyType != typeof(string)
                && property.GetValue(value) is { } nested
                && MayContainMediaPaths(nested, nested.GetType(), scan, ref remaining))
            {
                return true;
            }
        }

        return false;
    }

    private static bool JsonMayContainMediaPaths(JsonNode node, ref int remaining)
    {
        if (node is JsonObject obj)
        {
            foreach (var property in obj)
            {
                remaining--;
                if (remaining <= 0)
                {
                    return false;
                }

                if (property.Key.Equals("Path", StringComparison.OrdinalIgnoreCase)
                    || property.Key.Equals("MediaSources", StringComparison.OrdinalIgnoreCase)
                    || property.Key.Equals("MediaStreams", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (property.Value is not null && JsonMayContainMediaPaths(property.Value, ref remaining))
                {
                    return true;
                }
            }

            return false;
        }

        if (node is JsonArray array)
        {
            foreach (var child in array)
            {
                remaining--;
                if (remaining <= 0)
                {
                    return false;
                }

                if (child is not null && JsonMayContainMediaPaths(child, ref remaining))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private const int MaxScanNodes = 512;

    private sealed class StructureScan
    {
        private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);

        internal bool Contains(object value) => _seen.Contains(value);

        internal void Add(object value) => _seen.Add(value);
    }

    private static Guid? TryGetRequestItemId(HttpContext context)
    {
        if (context.Request.RouteValues.TryGetValue("itemId", out var routeValue)
            && Guid.TryParse(Convert.ToString(routeValue), out var routeId)
            && routeId != Guid.Empty)
        {
            return routeId;
        }

        var path = context.Request.Path.Value;
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < segments.Length; i++)
        {
            if (string.Equals(segments[i], "Items", StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(segments[i + 1], out var itemId)
                && itemId != Guid.Empty)
            {
                return itemId;
            }
        }

        return null;
    }
}
