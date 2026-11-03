using System;
using MediaBrowser.Model.Plugins;

namespace FastSTRM.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public const int MaxBackgroundProbeDelaySeconds = 3600;

    public const int MinConcurrentProbes = 1;

    public const int MaxConcurrentProbesLimit = 16;

    public bool EnableAutoProbe { get; set; }

    public bool SkipProbeForUnprobedStrm { get; set; } = true;

    public bool EnableBackgroundProbeForUnprobedStrm { get; set; }

    public int BackgroundProbeDelaySeconds { get; set; } = 5;

    public bool CancelBackgroundProbeOnPlaybackStop { get; set; } = true;

    public int MaxConcurrentProbes { get; set; } = 1;

    public int GetBackgroundProbeDelaySeconds()
        => Math.Clamp(BackgroundProbeDelaySeconds, 0, MaxBackgroundProbeDelaySeconds);

    public int GetMaxConcurrentProbes()
        => Math.Clamp(MaxConcurrentProbes, MinConcurrentProbes, MaxConcurrentProbesLimit);
}
