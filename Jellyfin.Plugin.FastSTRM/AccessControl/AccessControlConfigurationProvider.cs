using FastSTRM.Configuration;

namespace FastSTRM.AccessControl;

internal interface IAccessControlConfigurationProvider
{
    PluginConfiguration? Current { get; }
}

internal sealed class PluginAccessControlConfigurationProvider : IAccessControlConfigurationProvider
{
    public PluginConfiguration? Current => Plugin.Instance?.Configuration;
}
