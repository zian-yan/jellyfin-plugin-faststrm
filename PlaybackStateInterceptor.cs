using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FastSTRM;

public sealed class PlaybackStateInterceptor : IUserDataManager, IDisposable
{
    private const int MaxPreservedItems = 8192;

    private readonly IUserDataManager _inner;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PlaybackStateInterceptor> _logger;

    private readonly bool _disposeInner;

    private readonly ConcurrentDictionary<Guid, byte> _preservedItems = new();

    public PlaybackStateInterceptor(
        IUserDataManager inner,
        IServiceProvider serviceProvider,
        ILogger<PlaybackStateInterceptor> logger,
        bool disposeInner)
    {
        _inner = inner;
        _serviceProvider = serviceProvider;
        _logger = logger;
        _disposeInner = disposeInner;
    }

    public event EventHandler<UserDataSaveEventArgs>? UserDataSaved
    {
        add => _inner.UserDataSaved += value;
        remove => _inner.UserDataSaved -= value;
    }

    public void SaveUserData(User user, BaseItem item, UserItemData userData, UserDataSaveReason reason, CancellationToken cancellationToken)
        => _inner.SaveUserData(user, item, userData, reason, cancellationToken);

    public void SaveUserData(User user, BaseItem item, UpdateUserItemDataDto userDataDto, UserDataSaveReason reason)
        => _inner.SaveUserData(user, item, userDataDto, reason);

    public UserItemData? GetUserData(User user, BaseItem item)
        => _inner.GetUserData(user, item);

    public UserItemDataDto? GetUserDataDto(BaseItem item, User user)
        => _inner.GetUserDataDto(item, user);

    public Dictionary<Guid, UserItemData> GetUserDataBatch(IReadOnlyList<BaseItem> items, User user)
        => _inner.GetUserDataBatch(items, user);

    public VersionResumeData? GetResumeUserData(User user, BaseItem item)
        => _inner.GetResumeUserData(user, item);

    public IReadOnlyDictionary<Guid, VersionResumeData> GetResumeUserDataBatch(IReadOnlyList<BaseItem> items, User user)
        => _inner.GetResumeUserDataBatch(items, user);

    public UserItemDataDto? GetUserDataDto(BaseItem item, BaseItemDto? itemDto, User user, DtoOptions options)
        => _inner.GetUserDataDto(item, itemDto, user, options);

    public bool UpdatePlayState(BaseItem item, UserItemData data, long? reportedPositionTicks)
    {
        if (IsStrmItem(item) && HasKnownRuntime(item))
        {
            _preservedItems.TryRemove(item.Id, out _);
        }

        if (reportedPositionTicks is >= 0
            && IsStrmItem(item)
            && item.SupportsPositionTicksResume
            && !HasKnownRuntime(item))
        {
            data.PlaybackPositionTicks = reportedPositionTicks.Value;

            var backgroundProbeDelaySeconds = Plugin.Instance?.Configuration
                is { SkipProbeForUnprobedStrm: true, EnableBackgroundProbeForUnprobedStrm: true } config
                    ? config.GetBackgroundProbeDelaySeconds()
                    : (int?)null;

            if (reportedPositionTicks.Value > 0)
            {
                if (_preservedItems.Count >= MaxPreservedItems)
                {
                    _preservedItems.Clear();
                }

                if (_preservedItems.TryAdd(item.Id, 0))
                {
                    if (backgroundProbeDelaySeconds.HasValue)
                    {
                        _logger.LogInformation(
                            "FastSTRM: Preserving playback position {Position} for {Name} because its duration is not known yet; probing in background so completion can be tracked",
                            reportedPositionTicks.Value,
                            LogSafe.Name(item));
                    }
                    else
                    {
                        _logger.LogInformation(
                            "FastSTRM: Preserving playback position {Position} for {Name} because its duration is not known yet; background probing is disabled, so completion cannot be tracked until a probe runs",
                            reportedPositionTicks.Value,
                            LogSafe.Name(item));
                    }
                }
            }

            if (backgroundProbeDelaySeconds.HasValue)
            {
                ScheduleBackgroundProbe(item, backgroundProbeDelaySeconds.Value);
            }

            return false;
        }

        return _inner.UpdatePlayState(item, data, reportedPositionTicks);
    }

    public void ResetPlaybackStreamSelections(User user, BaseItem item)
        => _inner.ResetPlaybackStreamSelections(user, item);

    private static bool IsStrmItem(BaseItem item)
        => item.Path is not null
           && item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase);

    private static bool HasKnownRuntime(BaseItem item)
        => item.RunTimeTicks.HasValue && item.RunTimeTicks.Value > 0;

    private void ScheduleBackgroundProbe(BaseItem item, int delaySeconds)
    {
        try
        {
            _serviceProvider.GetService<ProbeService>()?.SchedulePlaybackProbe(item, delaySeconds);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to schedule a background probe for {Name}", LogSafe.Name(item));
        }
    }

    public void Dispose()
    {
        if (_disposeInner && _inner is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
