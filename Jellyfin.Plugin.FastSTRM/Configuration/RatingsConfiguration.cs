using System;
using System.Globalization;

namespace FastSTRM.Configuration;

public class RatingsConfiguration
{
    public const bool DefaultEnableWebInjection = false;

    public const bool DefaultEnableMdbList = true;

    public const bool DefaultEnableTmdb = true;

    public const bool DefaultEnableAniList = false;

    public const bool DefaultEnableKinopoisk = false;

    public const bool DefaultEnableDouban = false;

    public const bool DefaultEnableAllocine = false;

    public const bool DefaultEnableCertifications = false;

    public const bool DefaultEnableEpisodeRatings = true;

    public const bool DefaultHideBuiltInRatings = true;

    public const bool DefaultShowSourceTooltip = true;

    public const int DefaultMaxRatingsPerItem = 6;

    public const int DefaultCacheMinutes = 720;

    public const int DefaultTimeoutSeconds = 8;

    public const int DefaultEnrichmentGraceMs = 1200;

    public const bool DefaultRequireAuthentication = true;

    public const int DefaultRateLimitPerMinute = 120;

    public const bool DefaultExposeErrors = false;

    public const int DefaultFailureThreshold = 3;

    public const int DefaultCooldownMinutes = 10;

    public const int DefaultCacheRetentionDays = 30;

    public const int DefaultMaxCacheEntries = 20000;

    public const int DefaultPrewarmMaxItems = 200;

    public const int DefaultPrewarmConcurrency = 2;

    public string MdbListApiKey { get; set; } = string.Empty;

    public string TmdbApiKey { get; set; } = string.Empty;

    public string KinopoiskApiKey { get; set; } = string.Empty;

    public bool EnableMdbList { get; set; } = DefaultEnableMdbList;

    public bool EnableTmdb { get; set; } = DefaultEnableTmdb;

    public bool EnableAniList { get; set; } = DefaultEnableAniList;

    public bool EnableKinopoisk { get; set; } = DefaultEnableKinopoisk;

    public bool EnableDouban { get; set; } = DefaultEnableDouban;

    public bool EnableAllocine { get; set; } = DefaultEnableAllocine;

    public bool EnableCertifications { get; set; } = DefaultEnableCertifications;

    public bool EnableEpisodeRatings { get; set; } = DefaultEnableEpisodeRatings;

    public bool HideBuiltInRatings { get; set; } = DefaultHideBuiltInRatings;

    public int MaxRatingsPerItem { get; set; } = DefaultMaxRatingsPerItem;

    public bool ShowSourceTooltip { get; set; } = DefaultShowSourceTooltip;

    public int CacheMinutes { get; set; } = DefaultCacheMinutes;

    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public int EnrichmentGraceMs { get; set; } = DefaultEnrichmentGraceMs;

    public string HttpProxy { get; set; } = string.Empty;

    public bool EnableWebInjection { get; set; } = DefaultEnableWebInjection;

    public bool RequireAuthentication { get; set; } = DefaultRequireAuthentication;

    public int RateLimitPerMinute { get; set; } = DefaultRateLimitPerMinute;

    public bool ExposeErrors { get; set; } = DefaultExposeErrors;

    public int FailureThreshold { get; set; } = DefaultFailureThreshold;

    public int CooldownMinutes { get; set; } = DefaultCooldownMinutes;

    public int CacheRetentionDays { get; set; } = DefaultCacheRetentionDays;

    public int MaxCacheEntries { get; set; } = DefaultMaxCacheEntries;

    public int PrewarmMaxItems { get; set; } = DefaultPrewarmMaxItems;

    public int PrewarmConcurrency { get; set; } = DefaultPrewarmConcurrency;

    public string ComputeSourcesFingerprint()
    {
        var maxRatings = Math.Clamp(MaxRatingsPerItem, 1, 20);
        return string.Concat(
            "m", EnableMdbList ? (string.IsNullOrWhiteSpace(MdbListApiKey) ? "1" : "2") : "0",
            "t", EnableTmdb ? (string.IsNullOrWhiteSpace(TmdbApiKey) ? "1" : "2") : "0",
            "a", EnableAniList ? "1" : "0",
            "k", EnableKinopoisk ? (string.IsNullOrWhiteSpace(KinopoiskApiKey) ? "1" : "2") : "0",
            "d", EnableDouban ? "1" : "0",
            "l", EnableAllocine ? "1" : "0",
            "c", EnableCertifications ? "1" : "0",
            "e", EnableEpisodeRatings ? "1" : "0",
            "x", maxRatings.ToString(CultureInfo.InvariantCulture));
    }
}
