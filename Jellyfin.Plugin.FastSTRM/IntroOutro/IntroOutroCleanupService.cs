using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroCleanupService : IIntroOutroCleanupService, IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSegmentManager _segmentManager;
    private readonly IntroOutroClearContext _clearContext;
    private readonly IntroOutroOperationGate _gate;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly ILogger<IntroOutroCleanupService> _logger;
    private readonly object _sync = new();
    private bool _running;
    private Guid? _libraryId;
    private string _libraryName = string.Empty;
    private IntroOutroCleanupState _state = IntroOutroCleanupState.Idle;
    private int _total;
    private int _processed;
    private int _itemsCleared;
    private int _segmentsCleared;
    private int _failed;
    private string? _message;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;

    public IntroOutroCleanupService(
        ILibraryManager libraryManager,
        IMediaSegmentManager segmentManager,
        IntroOutroClearContext clearContext,
        IntroOutroOperationGate gate,
        IHostApplicationLifetime applicationLifetime,
        ILogger<IntroOutroCleanupService> logger)
    {
        _libraryManager = libraryManager;
        _segmentManager = segmentManager;
        _clearContext = clearContext;
        _gate = gate;
        _applicationLifetime = applicationLifetime;
        _logger = logger;
    }

    public IntroOutroCleanupSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new IntroOutroCleanupSnapshot(
                _libraryId,
                _libraryName,
                _state,
                _total,
                _processed,
                _itemsCleared,
                _segmentsCleared,
                _failed,
                _message);
        }
    }

    public IntroOutroCleanupStartResult Start(Guid libraryId)
    {
        string? libraryName;
        try
        {
            libraryName = _libraryManager
                .GetVirtualFolders()
                .FirstOrDefault(folder => Guid.TryParse(folder.ItemId, out var folderId) && folderId == libraryId)
                ?.Name;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM intro/outro cleanup could not inspect libraries");
            return IntroOutroCleanupStartResult.LibraryNotFound;
        }

        if (libraryName is null)
        {
            return IntroOutroCleanupStartResult.LibraryNotFound;
        }

        var gateLease = _gate.TryEnter();
        if (gateLease is null)
        {
            return IntroOutroCleanupStartResult.Busy;
        }

        CancellationTokenSource stoppingCts;
        lock (_sync)
        {
            if (_running)
            {
                gateLease.Dispose();
                return IntroOutroCleanupStartResult.Busy;
            }

            _running = true;
            _libraryId = libraryId;
            _libraryName = libraryName;
            _state = IntroOutroCleanupState.Running;
            _total = 0;
            _processed = 0;
            _itemsCleared = 0;
            _segmentsCleared = 0;
            _failed = 0;
            _message = null;
            stoppingCts = CancellationTokenSource.CreateLinkedTokenSource(
                _applicationLifetime.ApplicationStopping);
            _runCts = stoppingCts;
            _runTask = Task.Run(
                () => RunAsync(libraryId, libraryName, gateLease, stoppingCts),
                CancellationToken.None);
        }

        return IntroOutroCleanupStartResult.Started;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_sync)
        {
            cts = _runCts;
            task = _runTask;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        if (task is null || task.IsCompleted)
        {
            return;
        }

        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "FastSTRM intro/outro cleanup did not finish within the shutdown wait; it will not submit further writes");
        }
    }

    private async Task RunAsync(
        Guid libraryId,
        string libraryName,
        IDisposable gateLease,
        CancellationTokenSource stoppingCts)
    {
        var cancellationToken = stoppingCts.Token;
        var state = IntroOutroCleanupState.Completed;
        try
        {
            // The gate lease is released exactly once, in the finally block.
            // A using block here would dispose it a second time on exit.
            cancellationToken.ThrowIfCancellationRequested();
            var items = IntroOutroLibraryItems.GetItems(_libraryManager, [libraryId]);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                _total = items.Count;
            }

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var displayLabel = IntroOutroItemLabel.Format(item, _libraryManager);
                try
                {
                    using var clearLease = _clearContext.Begin();
                    var runItem = IntroOutroItemLabel.CreateSegmentRunItem(item, displayLabel);
                    await _segmentManager.RunSegmentPluginProviders(
                            runItem,
                            CreateScopedLibraryOptions(item),
                            false,
                            cancellationToken)
                        .ConfigureAwait(false);

                    lock (_sync)
                    {
                        if (clearLease.Scope.ItemsWithSegments > 0)
                        {
                            _itemsCleared++;
                        }

                        _segmentsCleared += clearLease.Scope.Segments;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "FastSTRM intro/outro cleanup failed for {ItemLabel} ({ItemId}) in library {LibraryId}",
                        displayLabel,
                        item.Id,
                        libraryId);
                    lock (_sync)
                    {
                        _failed++;
                    }
                }
                finally
                {
                    lock (_sync)
                    {
                        _processed++;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            state = IntroOutroCleanupState.Cancelled;
        }
        catch (Exception ex)
        {
            state = IntroOutroCleanupState.Failed;
            _logger.LogError(
                ex,
                "FastSTRM intro/outro cleanup failed for library {LibraryId} ({LibraryName})",
                libraryId,
                libraryName);
        }
        finally
        {
            gateLease.Dispose();
            lock (_sync)
            {
                _running = false;
                _state = state;
                // The Web client renders localized text from State; keep Message free of UI copy.
                _message = null;
                if (ReferenceEquals(_runCts, stoppingCts))
                {
                    _runCts = null;
                }
            }

            stoppingCts.Dispose();

            _logger.LogInformation(
                "FastSTRM intro/outro cleanup for library {LibraryId} finished with state {State}: {Processed} processed, {ItemsCleared} items cleared, {SegmentsCleared} segments cleared, {Failed} failed",
                libraryId,
                state,
                _processed,
                _itemsCleared,
                _segmentsCleared,
                _failed);
        }
    }

    private LibraryOptions CreateScopedLibraryOptions(BaseItem item)
    {
        var disabled = _segmentManager
            .GetSupportedProviders(item)
            .Select(provider => provider.Name)
            .Where(name => !string.Equals(
                name,
                IntroOutroSegmentProvider.ProviderName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return new LibraryOptions
        {
            DisabledMediaSegmentProviders = disabled,
            MediaSegmentProviderOrder = [IntroOutroSegmentProvider.ProviderName]
        };
    }
}
