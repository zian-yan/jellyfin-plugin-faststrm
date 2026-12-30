using System;
using System.Collections.Generic;
using System.Linq;
using FastSTRM.Configuration;
using Microsoft.Extensions.Logging;

namespace FastSTRM.IntroOutro;

internal sealed class IntroOutroSettings
{
    public const int MaxApiKeyLength = 512;

    public static readonly IntroOutroSettings Empty = new(
        false,
        new Dictionary<Guid, IntroOutroSources>(),
        string.Empty,
        string.Empty,
        true,
        false);

    private IntroOutroSettings(
        bool enabled,
        IReadOnlyDictionary<Guid, IntroOutroSources> libraries,
        string theIntroDbApiKey,
        string theOtherDbApiKey,
        bool skipExistingSegments,
        bool allowMissingRuntime)
    {
        Enabled = enabled;
        Libraries = libraries;
        TheIntroDbApiKey = theIntroDbApiKey;
        TheOtherDbApiKey = theOtherDbApiKey;
        SkipExistingSegments = skipExistingSegments;
        AllowMissingRuntime = allowMissingRuntime;
    }

    public bool Enabled { get; }

    public IReadOnlyDictionary<Guid, IntroOutroSources> Libraries { get; }

    public string TheIntroDbApiKey { get; }

    public string TheOtherDbApiKey { get; }

    public bool SkipExistingSegments { get; }

    public bool AllowMissingRuntime { get; }

    public bool HasConfiguredLibraries => Libraries.Count > 0;

    public IntroOutroSources GetSources(IEnumerable<Guid> libraryIds)
    {
        var sources = IntroOutroSources.None;
        foreach (var libraryId in libraryIds)
        {
            if (Libraries.TryGetValue(libraryId, out var selected))
            {
                sources |= selected;
            }
        }

        return sources;
    }

    public string? GetApiKey(IntroOutroDataSource source)
        => source switch
        {
            IntroOutroDataSource.TheIntroDb => TheIntroDbApiKey,
            IntroOutroDataSource.TheOtherDb => TheOtherDbApiKey,
            _ => null
        };

    public static IntroOutroSettings From(PluginConfiguration? configuration)
    {
        if (configuration is null)
        {
            return Empty;
        }

        var merged = new Dictionary<Guid, IntroOutroSources>();
        var configured = configuration.IntroOutroLibraries;
        if (configured is not null)
        {
            foreach (var library in configured)
            {
                if (library is null || library.LibraryId == Guid.Empty)
                {
                    continue;
                }

                var sources = IntroOutroSources.None;
                if (library.UseTheIntroDb)
                {
                    sources |= IntroOutroSources.TheIntroDb;
                }

                if (library.UseTheOtherDb)
                {
                    sources |= IntroOutroSources.TheOtherDb;
                }

                if (library.UseIntroDb)
                {
                    sources |= IntroOutroSources.IntroDb;
                }

                if (sources == IntroOutroSources.None)
                {
                    continue;
                }

                merged[library.LibraryId] = merged.TryGetValue(library.LibraryId, out var existing)
                    ? existing | sources
                    : sources;
            }
        }

        return new IntroOutroSettings(
            configuration.EnableIntroOutroFetch,
            merged,
            NormalizeApiKey(configuration.IntroOutroTheIntroDbApiKey),
            NormalizeApiKey(configuration.IntroOutroTheOtherDbApiKey),
            configuration.IntroOutroSkipExistingSegments,
            configuration.IntroOutroAllowMissingRuntime);
    }

    public static string NormalizeApiKey(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length <= MaxApiKeyLength ? trimmed : trimmed[..MaxApiKeyLength];
    }
}

internal interface IIntroOutroSettingsProvider
{
    IntroOutroSettings GetCurrent();
}

internal sealed class PluginIntroOutroSettingsProvider : IIntroOutroSettingsProvider
{
    private readonly ILogger<PluginIntroOutroSettingsProvider> _logger;

    public PluginIntroOutroSettingsProvider(ILogger<PluginIntroOutroSettingsProvider> logger)
    {
        _logger = logger;
    }

    public IntroOutroSettings GetCurrent()
    {
        try
        {
            return IntroOutroSettings.From(Plugin.Instance?.Configuration);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FastSTRM: Unable to read intro/outro settings; keeping existing segments.");
            return IntroOutroSettings.Empty;
        }
    }
}
