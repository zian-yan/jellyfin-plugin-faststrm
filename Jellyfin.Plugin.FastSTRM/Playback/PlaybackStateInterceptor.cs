using System;
using System.Collections.Generic;
using System.Threading;
using FastSTRM.Common;
using FastSTRM.Configuration;
using FastSTRM.Probing;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Playback;

public sealed class PlaybackStateInterceptor : IUserDataManager, IDisposable
{
    private const int MaxPreservedItems = 8192;

    private readonly IUserDataManager _inner;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PlaybackStateInterceptor> _logger;
    private readonly PlaybackPolicyResolver _policyResolver;

    private ISessionManager? _sessionManager;

    private readonly bool _disposeInner;

    private readonly MarkerSet<Guid> _preserved = new(MaxPreservedItems);

    public PlaybackStateInterceptor(
        IUserDataManager inner,
        IServiceProvider serviceProvider,
        ILogger<PlaybackStateInterceptor> logger,
        PlaybackPolicyResolver policyResolver,
        bool disposeInner)
    {
        _inner = inner;
        _serviceProvider = serviceProvider;
        _logger = logger;
        _policyResolver = policyResolver;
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
        var isStrm = StrmItem.IsStrm(item);
        var hasRuntime = StrmItem.HasStreamInfo(item);

        if (isStrm && hasRuntime)
        {
            _preserved.Forget(item.Id);
        }

        if (reportedPositionTicks is >= 0
            && isStrm
            && item.SupportsPositionTicksResume
            && !hasRuntime)
        {
            data.PlaybackPositionTicks = reportedPositionTicks.Value;

            Guid? playingUserId = null;
            int? backgroundProbeDelaySeconds = null;
            var policy = _policyResolver.Resolve(null);
            if (TryResolvePlayingUserId(item, out playingUserId))
            {
                policy = playingUserId.HasValue
                    && _policyResolver.TryGetPlaybackPolicy(item.Id, playingUserId, out var playbackPolicy)
                    ? playbackPolicy
                    : _policyResolver.Resolve(playingUserId);

                backgroundProbeDelaySeconds = playingUserId.HasValue
                    && ProbeService.ShouldHandlePlaybackProbe(item, policy, out _)
                    ? policy.BackgroundProbeDelaySeconds
                    : (int?)null;
            }

            if (reportedPositionTicks.Value > 0 && _preserved.Mark(item.Id))
            {
                if (backgroundProbeDelaySeconds.HasValue)
                {
                    _logger.LogInformation(
                        "FastSTRM: Keeping playback position {Position} in memory for {Name} until a background probe in {Delay}s fills in its duration",
                        reportedPositionTicks.Value,
                        LogSafe.Name(item),
                        backgroundProbeDelaySeconds.Value);
                }
                else
                {
                    _logger.LogInformation(
                        "FastSTRM: Keeping playback position {Position} in memory for {Name} because no background probe is scheduled to supply a duration",
                        reportedPositionTicks.Value,
                        LogSafe.Name(item));
                }
            }

            if (backgroundProbeDelaySeconds.HasValue)
            {
                ScheduleBackgroundProbe(item, policy, backgroundProbeDelaySeconds.Value);
            }

            return false;
        }

        return _inner.UpdatePlayState(item, data, reportedPositionTicks);
    }

    public void ResetPlaybackStreamSelections(User user, BaseItem item)
        => _inner.ResetPlaybackStreamSelections(user, item);

    private bool TryResolvePlayingUserId(BaseItem item, out Guid? userId)
    {
        userId = null;
        try
        {
            var sessionManager = _sessionManager
                ??= _serviceProvider.GetService<ISessionManager>();

            if (sessionManager is null)
            {
                return true;
            }

            Guid? candidate = null;
            foreach (var session in sessionManager.Sessions)
            {
                if (session.NowPlayingItem is not null
                    && session.NowPlayingItem.Id == item.Id
                    && session.UserId != Guid.Empty)
                {
                    if (candidate is not null && candidate.Value != session.UserId)
                    {
                        // More than one user is playing the same item. A state update
                        // does not identify which one it belongs to, so do not guess or
                        // start a probe with another user's policy.
                        return false;
                    }

                    candidate = session.UserId;
                }
            }

            userId = candidate;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "FastSTRM: Unable to resolve the playing user for {Name}", LogSafe.Name(item));
        }

        return true;
    }

    private void ScheduleBackgroundProbe(BaseItem item, EffectivePlaybackPolicy policy, int delaySeconds)
        => ProbeService.ScheduleFromScope(_serviceProvider, item, policy, delaySeconds, _logger);

    public void Dispose()
    {
        if (_disposeInner && _inner is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
