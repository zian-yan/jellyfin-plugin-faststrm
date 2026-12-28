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
            ? _resolveItem(routeItemId.Value)
            : null;

        return Visit(
            root,
            new VisitContext(
                IsMedia: routeItemId.HasValue && routeItemId.Value != Guid.Empty,
                InheritedItem: routeItem));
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

        var hasId = TryGetId(obj, out var itemId);
        var ownTarget = hasId ? _resolveItem(itemId) : context.InheritedItem;
        // Unknown is not the same as confirmed non-STRM. Never use an
        // unchecked library lookup or read a descriptor named by the DTO.
        var maskUnknown = context.IsMedia || hasId;
        var keys = new List<string>(obj.Count);
        foreach (var property in obj)
        {
            keys.Add(property.Key);
            maskUnknown |= property.Key.Equals("MediaSources", StringComparison.OrdinalIgnoreCase)
                || property.Key.Equals("MediaType", StringComparison.OrdinalIgnoreCase);
        }

        var changed = false;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var value = obj[key];

            if (string.Equals(key, "Path", StringComparison.OrdinalIgnoreCase))
            {
                if (value is JsonValue pathValue
                    && pathValue.TryGetValue<string>(out var path)
                    && (ownTarget is not null ? StrmItem.IsStrm(ownTarget)
                        : maskUnknown || path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)))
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
                // External subtitle/attachment streams can carry their own Path.
                // Traverse them with the enclosing media item context so those
                // paths are redacted only when the owning item is a STRM item.
                changed |= Visit(
                    value,
                    new VisitContext(IsMedia: context.IsMedia || hasId || ownTarget is not null || maskUnknown, InheritedItem: ownTarget));
                continue;
            }

            if (string.Equals(key, "MediaSources", StringComparison.OrdinalIgnoreCase))
            {
                changed |= Visit(value, new VisitContext(IsMedia: true, InheritedItem: ownTarget));
                continue;
            }

            changed |= Visit(value, default);
        }

        return changed;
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

    private readonly record struct VisitContext(bool IsMedia, BaseItem? InheritedItem);
}
