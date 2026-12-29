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
        if (IsScalarType(type))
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
        if (value is null)
        {
            return false;
        }

        if (remaining <= 0)
        {
            return true;
        }

        remaining--;
        var valueType = value.GetType();
        if (IsScalarType(valueType))
        {
            return false;
        }

        if (value is JsonElement jsonElement)
        {
            return jsonElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }

        if (value is JsonDocument)
        {
            return true;
        }

        if (!valueType.IsValueType && scan.Contains(value))
        {
            return false;
        }

        if (value is JsonNode jsonNode)
        {
            return JsonMayContainMediaPaths(jsonNode, ref remaining);
        }

        if (value is System.Collections.IDictionary dictionary)
        {
            if (!valueType.IsValueType)
            {
                scan.Add(value);
            }

            foreach (System.Collections.DictionaryEntry entry in dictionary)
            {
                remaining--;
                if (remaining <= 0)
                {
                    return true;
                }

                if (entry.Key is string key && IsMediaPathPropertyName(key))
                {
                    return true;
                }

                if (entry.Value is not null
                    && MayContainMediaPaths(entry.Value, entry.Value.GetType(), scan, ref remaining))
                {
                    return true;
                }
            }

            return false;
        }

        if (value is System.Collections.IEnumerable enumerable)
        {
            if (!valueType.IsValueType)
            {
                scan.Add(value);
            }

            foreach (var item in enumerable)
            {
                if (remaining <= 0)
                {
                    return true;
                }

                if (item is not null && MayContainMediaPaths(item, item.GetType(), scan, ref remaining))
                {
                    return true;
                }
            }

            return false;
        }

        if (!valueType.IsValueType)
        {
            scan.Add(value);
        }

        foreach (var property in valueType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (IsMediaPathPropertyName(property.Name))
            {
                return true;
            }

            if (!IsScalarType(property.PropertyType)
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
        if (remaining <= 0)
        {
            return true;
        }

        if (node is JsonObject obj)
        {
            foreach (var property in obj)
            {
                remaining--;
                if (remaining <= 0)
                {
                    return true;
                }

                if (IsMediaPathPropertyName(property.Key))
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
                    return true;
                }

                if (child is not null && JsonMayContainMediaPaths(child, ref remaining))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsMediaPathPropertyName(string name)
        => name.Equals("Path", StringComparison.OrdinalIgnoreCase)
            || name.Equals("MediaSources", StringComparison.OrdinalIgnoreCase)
            || name.Equals("MediaStreams", StringComparison.OrdinalIgnoreCase);

    private static bool IsScalarType(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying == typeof(string)
            || underlying.IsPrimitive
            || underlying.IsEnum
            || underlying == typeof(decimal)
            || underlying == typeof(Guid)
            || underlying == typeof(DateTime)
            || underlying == typeof(DateTimeOffset)
            || underlying == typeof(TimeSpan)
            || underlying == typeof(DateOnly)
            || underlying == typeof(TimeOnly);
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
