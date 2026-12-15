using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace FastSTRM.IntroOutro;

internal static class IntroOutroLibraryItems
{
    public static IReadOnlyList<BaseItem> GetItems(
        ILibraryManager libraryManager,
        IEnumerable<Guid> libraryIds)
    {
        var items = new List<BaseItem>();
        var seen = new HashSet<Guid>();
        foreach (var libraryId in libraryIds.Distinct())
        {
            var found = libraryManager.GetItemList(new InternalItemsQuery
            {
                AncestorIds = [libraryId],
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
                MediaTypes = [MediaType.Video],
                IsVirtualItem = false,
                IsMissing = false,
                Recursive = true
            });

            foreach (var item in found)
            {
                if ((item is MediaBrowser.Controller.Entities.Movies.Movie
                     or MediaBrowser.Controller.Entities.TV.Episode)
                    && seen.Add(item.Id))
                {
                    items.Add(item);
                }
            }
        }

        items.Sort((left, right) =>
        {
            var name = string.Compare(left.SortName, right.SortName, StringComparison.OrdinalIgnoreCase);
            return name != 0 ? name : left.Id.CompareTo(right.Id);
        });
        return items;
    }
}
