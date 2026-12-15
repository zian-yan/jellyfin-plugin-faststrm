using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

public sealed class IntroOutroFetchTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSegmentManager _segmentManager;
    private readonly IIntroOutroSettingsProvider _settingsProvider;
    private readonly IntroOutroOperationGate _gate;
    private readonly ILogger<IntroOutroFetchTask> _logger;

    public IntroOutroFetchTask(IServiceProvider serviceProvider)
        : this(
            serviceProvider.GetRequiredService<ILibraryManager>(),
            serviceProvider.GetRequiredService<IMediaSegmentManager>(),
            serviceProvider.GetRequiredService<IIntroOutroSettingsProvider>(),
            serviceProvider.GetRequiredService<IntroOutroOperationGate>(),
            serviceProvider.GetRequiredService<ILogger<IntroOutroFetchTask>>())
    {
    }

    internal IntroOutroFetchTask(
        ILibraryManager libraryManager,
        IMediaSegmentManager segmentManager,
        IIntroOutroSettingsProvider settingsProvider,
        IntroOutroOperationGate gate,
        ILogger<IntroOutroFetchTask> logger)
    {
        _libraryManager = libraryManager;
        _segmentManager = segmentManager;
        _settingsProvider = settingsProvider;
        _gate = gate;
        _logger = logger;
    }

    public string Name => "获取片头、回顾、预告、广告与片尾分段";

    public string Key => "FastSTRM.IntroOutro.Fetch";

    public string Description => "按媒体库配置从 TheIntroDB 和 TheOtherDB 获取媒体分段，不删除其他提供者的数据。";

    public string Category => "FastSTRM";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var settings = _settingsProvider.GetCurrent();
        if (!settings.Enabled || !settings.HasConfiguredLibraries)
        {
            _logger.LogInformation(
                "FastSTRM intro/outro fetch skipped: the feature is disabled or no library is configured");
            progress?.Report(100);
            return;
        }

        using var gateLease = _gate.TryEnter();
        if (gateLease is null)
        {
            _logger.LogWarning("FastSTRM intro/outro fetch skipped: an intro/outro cleanup is running");
            progress?.Report(100);
            return;
        }

        var items = IntroOutroLibraryItems.GetItems(_libraryManager, settings.Libraries.Keys);
        var total = items.Count;
        if (total == 0)
        {
            _logger.LogInformation("FastSTRM intro/outro fetch found no playable movie or episode in the selected libraries");
            progress?.Report(100);
            return;
        }

        var processed = 0;
        var disabledInLibrary = 0;
        var failed = 0;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var libraryOptions = _libraryManager.GetLibraryOptions(item);
                if (libraryOptions is not null
                    && libraryOptions.DisabledMediaSegmentProviders?.Contains(
                        IntroOutroSegmentProvider.ProviderName,
                        StringComparer.OrdinalIgnoreCase) == true)
                {
                    disabledInLibrary++;
                    continue;
                }

                await _segmentManager.RunSegmentPluginProviders(
                        item,
                        CreateScopedLibraryOptions(item),
                        false,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                _logger.LogWarning(
                    ex,
                    "FastSTRM intro/outro fetch failed for item {ItemId} ({ItemName})",
                    item.Id,
                    item.Name);
            }
            finally
            {
                processed++;
                progress?.Report(processed * 100d / total);
            }
        }

        _logger.LogInformation(
            "FastSTRM intro/outro fetch finished: {Processed} items, {DisabledInLibrary} skipped because the provider is disabled in their library, {Failed} failed",
            processed,
            disabledInLibrary,
            failed);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        => Array.Empty<TaskTriggerInfo>();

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
