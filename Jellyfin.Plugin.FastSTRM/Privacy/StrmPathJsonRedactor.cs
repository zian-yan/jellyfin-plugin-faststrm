using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using FastSTRM.Common;
using MediaBrowser.Controller.Entities;

namespace FastSTRM.Privacy;

internal sealed class StrmPathJsonRedactor
{
    private readonly Func<Guid, BaseItem?> _resolveItem;

    internal StrmPathJsonRedactor(Func<Guid, BaseItem?> resolveItem)
    {
        _resolveItem = resolveItem ?? throw new ArgumentNullException(nameof(resolveItem));
    }

    internal bool Redact(JsonNode? root, Guid? routeItemId)
    {
        var routeItem = routeItemId.HasValue && routeItemId.Value != Guid.Empty
            ? ResolveStrmItem(routeItemId.Value)
            : null;

        return Visit(
            root,
            new VisitContext(
                IsRoot: true,
                InMediaSources: false,
                SkipPath: false,
                InheritedItem: routeItem,
                RouteItem: routeItem));
    }

    private bool Visit(JsonNode? node, VisitContext context)
    {
        if (node is JsonArray array)
        {
            var arrayChanged = false;
            foreach (var child in array)
            {
                arrayChanged |= Visit(child, context);
            }

            return arrayChanged;
        }

        if (node is not JsonObject obj)
        {
            return false;
        }

        var ownTarget = ResolveOwnTarget(obj, context);
        var keys = new List<string>(obj.Count);
        foreach (var property in obj)
        {
            keys.Add(property.Key);
        }

        var changed = false;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var value = obj[key];

            if (string.Equals(key, "Path", StringComparison.OrdinalIgnoreCase))
            {
                if (!context.SkipPath
                    && ownTarget is not null
                    && value is JsonValue pathValue
                    && pathValue.TryGetValue<string>(out var path))
                {
                    var replacement = StrmPathRedactor.RedactForStrm(path, ownTarget);
                    if (!string.Equals(replacement, path, StringComparison.Ordinal))
                    {
                        obj[key] = replacement;
                        changed = true;
                    }
                }

                continue;
            }

            if (string.Equals(key, "MediaStreams", StringComparison.OrdinalIgnoreCase))
            {
                changed |= Visit(
                    value,
                    new VisitContext(
                        IsRoot: false,
                        InMediaSources: false,
                        SkipPath: true,
                        InheritedItem: null,
                        RouteItem: context.RouteItem));
                continue;
            }

            if (string.Equals(key, "MediaSources", StringComparison.OrdinalIgnoreCase))
            {
                var inherited = context.IsRoot ? ownTarget ?? context.RouteItem : ownTarget;
                changed |= Visit(
                    value,
                    new VisitContext(
                        IsRoot: false,
                        InMediaSources: true,
                        SkipPath: context.SkipPath,
                        InheritedItem: inherited,
                        RouteItem: context.RouteItem));
                continue;
            }

            changed |= Visit(
                value,
                new VisitContext(
                    IsRoot: false,
                    InMediaSources: false,
                    SkipPath: context.SkipPath,
                    InheritedItem: null,
                    RouteItem: context.RouteItem));
        }

        return changed;
    }

    private BaseItem? ResolveOwnTarget(JsonObject obj, VisitContext context)
    {
        if (TryGetId(obj, out var itemId))
        {
            var item = _resolveItem(itemId);
            if (item is not null)
            {
                return StrmItem.IsStrm(item) ? item : null;
            }
        }

        if (context.InMediaSources)
        {
            return context.InheritedItem;
        }

        return context.IsRoot ? context.RouteItem : null;
    }

    private BaseItem? ResolveStrmItem(Guid itemId)
    {
        var item = _resolveItem(itemId);
        return item is not null && StrmItem.IsStrm(item) ? item : null;
    }

    private static bool TryGetId(JsonObject obj, out Guid itemId)
    {
        itemId = Guid.Empty;

        foreach (var property in obj)
        {
            if (!string.Equals(property.Key, "Id", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value is JsonValue value
                   && value.TryGetValue<string>(out var text)
                   && Guid.TryParse(text, out itemId)
                   && itemId != Guid.Empty;
        }

        return false;
    }

    private readonly record struct VisitContext(
        bool IsRoot,
        bool InMediaSources,
        bool SkipPath,
        BaseItem? InheritedItem,
        BaseItem? RouteItem);
}
