using System;
using System.Collections.Generic;
using MediaBrowser.Model.Plugins;

namespace FastSTRM.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public const int MaxBackgroundProbeDelaySeconds = 3600;

    public const int MinConcurrentProbes = 1;

    public const int MaxConcurrentProbesLimit = 16;

    public const int MaxUserPolicies = 1000;

    public const int MaxStrmPathAllowedUsers = 1000;

    public const bool DefaultEnableStrmPathPrivacy = false;

    public const bool DefaultEnableAccessControl = false;

    public const int MinRemoteSizeTimeoutSeconds = 1;

    public const int MaxRemoteSizeTimeoutSeconds = 60;

    public const int DefaultRemoteSizeTimeoutSeconds = 10;

    public const bool DefaultEnableIsoProbe = false;

    public const int MinIsoProbeTimeoutSeconds = 15;

    public const int MaxIsoProbeTimeoutSeconds = 600;

    public const int DefaultIsoProbeTimeoutSeconds = 120;

    public const int MinIsoProbeMaxDownloadMegabytes = 4;

    public const int MaxIsoProbeMaxDownloadMegabytes = 256;

    public const int DefaultIsoProbeMaxDownloadMegabytes = 16;

    public const bool DefaultEnableAutoProbe = false;

    public const bool DefaultSkipProbeForUnprobedStrm = true;

    public const bool DefaultEnableBackgroundProbeForUnprobedStrm = false;

    public const int DefaultBackgroundProbeDelaySeconds = 5;

    public const bool DefaultCancelBackgroundProbeOnPlaybackStop = true;

    public const bool DefaultAllowPrivateNetworkTargets = false;

    public const int MaxProbeIntervalMs = 60000;

    public const int MaxProbeBatchSize = 2000;

    public const int MaxProbeBatchPauseSeconds = 3600;

    public const bool DefaultEnableLiveTvDirectPlay = false;

    public const bool DefaultLiveTvDirectPlayIncludeManifest = false;

    public const bool DefaultLiveTvDirectPlayWebCompat = true;

    public const string DefaultLiveTvDirectPlayClientBlacklist = "";

    public const string DefaultSubtitleStreamClientBlacklist = "";

    public const bool DefaultEnableStrmDirectRedirect = false;

    public const bool DefaultStrmDirectRedirectFollow302 = true;

    public const int DefaultStrmDirectRedirectTimeoutSeconds = 10;

    public const int MinStrmDirectRedirectTimeoutSeconds = 1;

    public const int MaxStrmDirectRedirectTimeoutSeconds = 10;

    public const bool DefaultStrmDirectRedirectIncludeAudio = true;

    public const bool DefaultStrmDirectRedirectIncludeManifest = false;

    public const bool DefaultStrmDirectRedirectRequireRange = false;

    public const bool DefaultStrmDirectRedirectPublishResolvedUrl = false;

    public const bool DefaultStrmDirectRedirectProxy = false;

    public const bool DefaultStrmDirectRedirectRequireStatic = false;

    public const string DefaultStrmDirectRedirectClientBlacklist = "Jellyfin Web";

    public const bool DefaultIntroOutroSkipExistingSegments = true;

    public const bool DefaultIntroOutroAllowMissingRuntime = false;

    public const bool DefaultEnableWebIntroOutroCard = false;

    public const bool DefaultEnableWebExternalPlayers = true;

    public const bool DefaultEnableWebSeriesProbe = true;

    public const bool DefaultEnableWebIconMetadataCss = false;

    public const bool DefaultEnableWebAbyssThemeCss = false;

    public bool EnableAutoProbe { get; set; } = DefaultEnableAutoProbe;

    public bool SkipProbeForUnprobedStrm { get; set; } = DefaultSkipProbeForUnprobedStrm;

    public bool EnableBackgroundProbeForUnprobedStrm { get; set; } = DefaultEnableBackgroundProbeForUnprobedStrm;

    public int BackgroundProbeDelaySeconds { get; set; } = DefaultBackgroundProbeDelaySeconds;

    public bool CancelBackgroundProbeOnPlaybackStop { get; set; } = DefaultCancelBackgroundProbeOnPlaybackStop;

    public int MaxConcurrentProbes { get; set; } = MinConcurrentProbes;

    public int RemoteSizeTimeoutSeconds { get; set; } = DefaultRemoteSizeTimeoutSeconds;

    public bool EnableIsoProbe { get; set; } = DefaultEnableIsoProbe;

    public int IsoProbeTimeoutSeconds { get; set; } = DefaultIsoProbeTimeoutSeconds;

    public int IsoProbeMaxDownloadMegabytes { get; set; } = DefaultIsoProbeMaxDownloadMegabytes;

    public bool AllowPrivateNetworkTargets { get; set; } = DefaultAllowPrivateNetworkTargets;

    public int ProbeIntervalMs { get; set; }

    public int ProbeBatchSize { get; set; }

    public int ProbeBatchPauseSeconds { get; set; }

    public List<UserPlaybackPolicy> UserPolicies { get; set; } = new();

    public bool EnableLiveTvDirectPlay { get; set; } = DefaultEnableLiveTvDirectPlay;

    public bool LiveTvDirectPlayIncludeManifest { get; set; } = DefaultLiveTvDirectPlayIncludeManifest;

    public bool LiveTvDirectPlayWebCompat { get; set; } = DefaultLiveTvDirectPlayWebCompat;

    public string LiveTvDirectPlayClientBlacklist { get; set; } = DefaultLiveTvDirectPlayClientBlacklist;

    public string SubtitleStreamClientBlacklist { get; set; } = DefaultSubtitleStreamClientBlacklist;

    public bool EnableAccessControl { get; set; } = DefaultEnableAccessControl;

    public List<AccessControlRule> AccessControlRules { get; set; } = new();

    public bool EnableStrmPathPrivacy { get; set; } = DefaultEnableStrmPathPrivacy;

    public List<Guid> StrmPathAllowedUserIds { get; set; } = new();

    public bool EnableStrmDirectRedirect { get; set; } = DefaultEnableStrmDirectRedirect;

    public bool StrmDirectRedirectFollow302 { get; set; } = DefaultStrmDirectRedirectFollow302;

    public int StrmDirectRedirectTimeoutSeconds { get; set; } = DefaultStrmDirectRedirectTimeoutSeconds;

    public bool StrmDirectRedirectIncludeAudio { get; set; } = DefaultStrmDirectRedirectIncludeAudio;

    public bool StrmDirectRedirectIncludeManifest { get; set; } = DefaultStrmDirectRedirectIncludeManifest;

    public bool StrmDirectRedirectRequireRange { get; set; } = DefaultStrmDirectRedirectRequireRange;

    public bool StrmDirectRedirectPublishResolvedUrl { get; set; } = DefaultStrmDirectRedirectPublishResolvedUrl;

    public bool StrmDirectRedirectProxy { get; set; } = DefaultStrmDirectRedirectProxy;

    public bool StrmDirectRedirectRequireStatic { get; set; } = DefaultStrmDirectRedirectRequireStatic;

    public string StrmDirectRedirectClientBlacklist { get; set; } = DefaultStrmDirectRedirectClientBlacklist;

    public string StrmDirectRedirectLibraryPrefixes { get; set; } = string.Empty;

    public string StrmDirectRedirectUrlRewrites { get; set; } = string.Empty;

    public bool EnableIntroOutroFetch { get; set; }

    public bool IntroOutroSkipExistingSegments { get; set; } = DefaultIntroOutroSkipExistingSegments;

    public bool IntroOutroAllowMissingRuntime { get; set; } = DefaultIntroOutroAllowMissingRuntime;

    public bool EnableWebIntroOutroCard { get; set; } = DefaultEnableWebIntroOutroCard;

    public bool EnableWebExternalPlayers { get; set; } = DefaultEnableWebExternalPlayers;

    public bool EnableWebSeriesProbe { get; set; } = DefaultEnableWebSeriesProbe;

    public bool EnableWebIconMetadataCss { get; set; } = DefaultEnableWebIconMetadataCss;

    public bool EnableWebAbyssThemeCss { get; set; } = DefaultEnableWebAbyssThemeCss;

    public RatingsConfiguration Ratings { get; set; } = new();

    public List<IntroOutroLibraryConfiguration> IntroOutroLibraries { get; set; } = new();

    public string IntroOutroTheIntroDbApiKey { get; set; } = string.Empty;

    public string IntroOutroTheOtherDbApiKey { get; set; } = string.Empty;

    public int GetProbeIntervalMs()
        => Math.Clamp(ProbeIntervalMs, 0, MaxProbeIntervalMs);

    public int GetProbeBatchSize()
        => Math.Clamp(ProbeBatchSize, 0, MaxProbeBatchSize);

    public int GetProbeBatchPauseSeconds()
        => Math.Clamp(ProbeBatchPauseSeconds, 0, MaxProbeBatchPauseSeconds);

    public int GetBackgroundProbeDelaySeconds()
        => Math.Clamp(BackgroundProbeDelaySeconds, 0, MaxBackgroundProbeDelaySeconds);

    public int GetMaxConcurrentProbes()
        => Math.Clamp(MaxConcurrentProbes, MinConcurrentProbes, MaxConcurrentProbesLimit);

    public int GetRemoteSizeTimeoutSeconds()
        => Math.Clamp(RemoteSizeTimeoutSeconds, MinRemoteSizeTimeoutSeconds, MaxRemoteSizeTimeoutSeconds);

    public int GetIsoProbeTimeoutSeconds()
        => Math.Clamp(IsoProbeTimeoutSeconds, MinIsoProbeTimeoutSeconds, MaxIsoProbeTimeoutSeconds);

    public int GetIsoProbeMaxDownloadMegabytes()
        => Math.Clamp(
            IsoProbeMaxDownloadMegabytes,
            MinIsoProbeMaxDownloadMegabytes,
            MaxIsoProbeMaxDownloadMegabytes);

    public int GetStrmDirectRedirectTimeoutSeconds()
        => Math.Clamp(
            StrmDirectRedirectTimeoutSeconds,
            MinStrmDirectRedirectTimeoutSeconds,
            MaxStrmDirectRedirectTimeoutSeconds);

    public RatingsConfiguration GetRatingsConfiguration()
        => Ratings ??= new RatingsConfiguration();

    public EffectivePlaybackPolicy GetGlobalPlaybackPolicy()
    {
        var skipProbe = SkipProbeForUnprobedStrm;

        return new EffectivePlaybackPolicy(
            skipProbe,
            skipProbe && EnableBackgroundProbeForUnprobedStrm,
            GetBackgroundProbeDelaySeconds(),
            CancelBackgroundProbeOnPlaybackStop,
            PlaybackPolicySource.Global,
            null);
    }
}
