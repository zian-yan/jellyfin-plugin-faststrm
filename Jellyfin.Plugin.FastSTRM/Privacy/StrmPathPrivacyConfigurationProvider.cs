using FastSTRM.Configuration;

namespace FastSTRM.Privacy;

internal interface IStrmPathPrivacyConfigurationProvider
{
    PluginConfiguration? Current { get; }
}

internal sealed class PluginStrmPathPrivacyConfigurationProvider : IStrmPathPrivacyConfigurationProvider
{
    public PluginConfiguration? Current => Plugin.Instance?.Configuration;
}
