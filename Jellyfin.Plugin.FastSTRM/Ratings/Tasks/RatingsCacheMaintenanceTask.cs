using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Ratings.Core;
using FastSTRM.Ratings.Sources;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Ratings.Tasks;

public sealed class RatingsCacheMaintenanceTask : IScheduledTask
{
    private readonly RatingCache _cache;
    private readonly RequestThrottle _throttle;
    private readonly WikidataHelper _wikidata;
    private readonly ILogger<RatingsCacheMaintenanceTask> _logger;

    public RatingsCacheMaintenanceTask(
        RatingCache cache,
        RequestThrottle throttle,
        WikidataHelper wikidata,
        ILogger<RatingsCacheMaintenanceTask> logger)
    {
        _cache = cache;
        _throttle = throttle;
        _wikidata = wikidata;
        _logger = logger;
    }

    public string Name => "评分缓存维护";

    public string Key => "FastSTRM.Ratings.CacheMaintenance";

    public string Description => "清理 FastSTRM 外部评分模块中超过保留期的评分缓存、过期负缓存、过期限流记录与 Wikidata 映射缓存；刚过期但仍在保留期内的评分会保留，用于详情页秒开与后台刷新。";

    public string Category => "FastSTRM";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var removedCache = _cache.Prune();
        var removedThrottle = _throttle.Prune();
        var removedWikidata = _wikidata.Prune();
        _logger.LogInformation(
            "[Ratings] 缓存维护完成：评分清理 {RemovedCache} 条（剩余 {RemainingCache}），限流桶清理 {RemovedThrottle} 条（剩余 {RemainingThrottle}），Wikidata 清理 {RemovedWikidata} 条（剩余 {RemainingWikidata}）",
            removedCache,
            _cache.Count,
            removedThrottle,
            _throttle.TrackedClients,
            removedWikidata,
            _wikidata.Count);
        progress?.Report(100);
        return Task.CompletedTask;
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(6).Ticks
        };
    }
}
