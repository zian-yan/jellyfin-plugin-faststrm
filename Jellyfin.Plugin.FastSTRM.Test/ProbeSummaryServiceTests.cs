using System;
using System.Collections.Generic;
using System.Reflection;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public sealed class ProbeSummaryServiceTests
{
    [Fact]
    public void GetStrmItems_CachesUntilLibraryIsInvalidated()
    {
        var strmId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var ids = new[] { strmId, otherId };
        var videos = new List<BaseItem>
        {
            new Video { Id = strmId, Path = "/media/episode.strm", Name = "episode" },
            new Video { Id = otherId, Path = "/media/movie.mkv", Name = "movie" }
        };

        var idQueries = 0;
        var library = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)library).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemIds))
            {
                idQueries++;
                return ids;
            }

            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return videos;
            }

            return null;
        };

        var service = new ProbeSummaryService(library, NullLogger.Instance);

        var first = service.GetStrmItems();
        Assert.Single(first);
        Assert.Equal(1, idQueries);

        var cached = service.GetStrmItems();
        Assert.Single(cached);
        Assert.Equal(1, idQueries);

        service.Invalidate();
        var refreshed = service.GetStrmItems();
        Assert.Single(refreshed);
        Assert.Equal(2, idQueries);
    }

    public class FakeLibraryManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }
}
