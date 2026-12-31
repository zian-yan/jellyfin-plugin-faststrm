using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FastSTRM.Test;

public sealed class DetailProbeCoordinatorTests
{
    private static (DetailProbeCoordinator Coordinator, Movie Movie) Create(bool probeSucceeds, bool probedMovie, bool throwOnProbe = false)
    {
        var movie = probedMovie
            ? new Movie { Id = Guid.NewGuid(), Path = "/media/movie.strm", Name = "Movie", RunTimeTicks = 1_000_000_000 }
            : new Movie { Id = Guid.NewGuid(), Path = "/media/movie.strm", Name = "Movie" };

        var library = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)library).Handler = (method, arguments) =>
            method.Name == nameof(ILibraryManager.GetItemById)
            && arguments is { Length: > 0 }
            && arguments[0] is Guid id
            && id == movie.Id
                ? movie
                : null;

        var coordinator = new DetailProbeCoordinator(
            library,
            NullLogger.Instance,
            (work, _, _, _, onStarted) =>
            {
                onStarted?.Invoke();
                using var cts = new CancellationTokenSource();
                work(cts, 1).GetAwaiter().GetResult();
                return true;
            },
            (_, _) =>
            {
                if (throwOnProbe)
                {
                    throw new InvalidOperationException("probe failed");
                }

                return Task.FromResult(probeSucceeds && !probedMovie);
            },
            (_, _) => { },
            (_, cts) => cts.Dispose(),
            () => { });

        return (coordinator, movie);
    }

    [Fact]
    public void NoUnprobedItems_ReportsStructuredCodeAndEmptyMessage()
    {
        var (coordinator, movie) = Create(probeSucceeds: true, probedMovie: true);

        Assert.Equal(SeriesProbeStartResult.Started, coordinator.Start(movie.Id));
        var status = coordinator.GetStatus(movie.Id);

        Assert.NotNull(status);
        Assert.Equal("Completed", status!.State);
        Assert.Equal("NoUnprobedItems", status.MessageCode);
        Assert.Equal(string.Empty, status.Message);
        Assert.Equal(0, status.RunTotal);
    }

    [Fact]
    public void SuccessfulProbe_ReportsCompletedCode()
    {
        var (coordinator, movie) = Create(probeSucceeds: true, probedMovie: false);

        Assert.Equal(SeriesProbeStartResult.Started, coordinator.Start(movie.Id));
        var status = coordinator.GetStatus(movie.Id);

        Assert.NotNull(status);
        Assert.Equal("Completed", status!.State);
        Assert.Equal("Completed", status.MessageCode);
        Assert.True(status.Success);
        Assert.Equal(1, status.RunTotal);
        Assert.Equal(1, status.Processed);
        Assert.Equal(1, status.Supplemented);
        Assert.Equal(0, status.Failed);
        Assert.Equal(string.Empty, status.Message);
    }

    [Fact]
    public void FailedCandidate_ReportsCompletedWithFailuresCode()
    {
        var (coordinator, movie) = Create(probeSucceeds: false, probedMovie: false);

        Assert.Equal(SeriesProbeStartResult.Started, coordinator.Start(movie.Id));
        var status = coordinator.GetStatus(movie.Id);

        Assert.NotNull(status);
        Assert.Equal("Completed", status!.State);
        Assert.Equal("CompletedWithFailures", status.MessageCode);
        Assert.False(status.Success);
        Assert.Equal(1, status.RunTotal);
        Assert.Equal(1, status.Processed);
        Assert.Equal(0, status.Supplemented);
        Assert.Equal(1, status.Failed);
        Assert.Equal(string.Empty, status.Message);
    }

    [Fact]
    public void UnexpectedException_ReportsFailedCode()
    {
        var (coordinator, movie) = Create(probeSucceeds: false, probedMovie: false, throwOnProbe: true);

        Assert.Equal(SeriesProbeStartResult.Started, coordinator.Start(movie.Id));
        var status = coordinator.GetStatus(movie.Id);

        Assert.NotNull(status);
        Assert.Equal("Failed", status!.State);
        Assert.Equal("Failed", status.MessageCode);
        Assert.Equal(string.Empty, status.Message);
    }

    [Fact]
    public void UnknownTarget_StartReturnsNotFound()
    {
        var (coordinator, _) = Create(probeSucceeds: true, probedMovie: false);

        Assert.Equal(SeriesProbeStartResult.NotFound, coordinator.Start(Guid.NewGuid()));
        Assert.Null(coordinator.GetStatus(Guid.NewGuid()));
    }

    [Fact]
    public void DeletedCandidate_BeforeProbe_CountsAsFailedWithoutInvokingProbe()
    {
        var series = new Series { Id = Guid.NewGuid(), Name = "Show" };
        var episode = new Episode { Id = Guid.NewGuid(), Path = "/media/ep1.strm", Name = "Ep1" };
        var probeCalls = 0;

        var library = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)library).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemById)
                && arguments is { Length: > 0 }
                && arguments[0] is Guid id
                && id == series.Id)
            {
                return series;
            }

            if (method.Name == nameof(ILibraryManager.GetItemList))
            {
                return new System.Collections.Generic.List<BaseItem> { episode };
            }

            return null;
        };

        var coordinator = new DetailProbeCoordinator(
            library,
            NullLogger.Instance,
            (work, _, _, _, onStarted) =>
            {
                onStarted?.Invoke();
                using var cts = new CancellationTokenSource();
                work(cts, 1).GetAwaiter().GetResult();
                return true;
            },
            (_, _) =>
            {
                probeCalls++;
                return Task.FromResult(true);
            },
            (_, _) => { },
            (_, cts) => cts.Dispose(),
            () => { });

        Assert.Equal(SeriesProbeStartResult.Started, coordinator.Start(series.Id));
        var status = coordinator.GetStatus(series.Id);

        Assert.NotNull(status);
        Assert.Equal(0, probeCalls);
        Assert.Equal("Completed", status!.State);
        Assert.Equal("CompletedWithFailures", status.MessageCode);
        Assert.False(status.Success);
        Assert.Equal(1, status.RunTotal);
        Assert.Equal(1, status.Processed);
        Assert.Equal(0, status.Supplemented);
        Assert.Equal(1, status.Failed);
    }

    [Fact]
    public void AlreadyProbedCandidate_BeforeProbe_CountsAsSupplementedWithoutInvokingProbe()
    {
        var movieId = Guid.NewGuid();
        var unprobed = new Movie { Id = movieId, Path = "/media/movie.strm", Name = "Movie" };
        var probed = new Movie { Id = movieId, Path = "/media/movie.strm", Name = "Movie", RunTimeTicks = 1_000_000_000 };
        var lookupCount = 0;
        var probeCalls = 0;

        var library = DispatchProxy.Create<ILibraryManager, FakeLibraryManager>();
        ((FakeLibraryManager)(object)library).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(ILibraryManager.GetItemById)
                && arguments is { Length: > 0 }
                && arguments[0] is Guid id
                && id == movieId)
            {
                lookupCount++;
                return lookupCount <= 2 ? unprobed : probed;
            }

            return null;
        };

        var coordinator = new DetailProbeCoordinator(
            library,
            NullLogger.Instance,
            (work, _, _, _, onStarted) =>
            {
                onStarted?.Invoke();
                using var cts = new CancellationTokenSource();
                work(cts, 1).GetAwaiter().GetResult();
                return true;
            },
            (_, _) =>
            {
                probeCalls++;
                return Task.FromResult(true);
            },
            (_, _) => { },
            (_, cts) => cts.Dispose(),
            () => { });

        Assert.Equal(SeriesProbeStartResult.Started, coordinator.Start(movieId));
        var status = coordinator.GetStatus(movieId);

        Assert.NotNull(status);
        Assert.Equal(0, probeCalls);
        Assert.Equal("Completed", status!.State);
        Assert.Equal("Completed", status.MessageCode);
        Assert.True(status.Success);
        Assert.Equal(1, status.RunTotal);
        Assert.Equal(1, status.Processed);
        Assert.Equal(1, status.Supplemented);
        Assert.Equal(0, status.Failed);
    }

    public class FakeLibraryManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }
}
