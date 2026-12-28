using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Probing;
using MediaBrowser.Controller.Entities.Movies;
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

    public class FakeLibraryManager : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!, args);
    }
}
