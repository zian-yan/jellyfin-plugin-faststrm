using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using FastSTRM.IntroOutro;
using FastSTRM.Playback;
using FastSTRM.Probing;
using FastSTRM.Probing.Iso;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastSTRM;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpContextAccessor();

        serviceCollection.AddSingleton(sp => new RemoteSizeService(
            sp.GetRequiredService<ILibraryManager>(),
            sp.GetRequiredService<ILogger<RemoteSizeService>>()));

        serviceCollection.AddSingleton<ProbeService>();
        serviceCollection.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ProbeService>());
        serviceCollection.AddSingleton<IsoMediaProbeService>();

        serviceCollection.AddSingleton<PlaybackPolicyResolver>();

        serviceCollection.AddSingleton<IIntroOutroSettingsProvider, PluginIntroOutroSettingsProvider>();
        serviceCollection.AddSingleton<IntroOutroClearContext>();
        serviceCollection.AddSingleton<IntroOutroOperationGate>();
        serviceCollection.AddSingleton<IIntroOutroSource>(sp => new TheIntroDbSource(
            CreateIntroOutroHttpClient(),
            sp.GetRequiredService<ILogger<TheIntroDbSource>>()));
        serviceCollection.AddSingleton<IIntroOutroSource>(sp => new TheOtherDbSource(
            CreateIntroOutroHttpClient(),
            sp.GetRequiredService<ILogger<TheOtherDbSource>>()));
        serviceCollection.AddSingleton<IntroOutroFetchCoordinator>();
        serviceCollection.AddSingleton<IntroOutroSegmentProvider>();
        serviceCollection.AddSingleton<IMediaSegmentProvider>(sp =>
            sp.GetRequiredService<IntroOutroSegmentProvider>());
        serviceCollection.AddSingleton<IScheduledTask>(sp => new IntroOutroFetchTask(
            sp.GetRequiredService<ILibraryManager>(),
            sp.GetRequiredService<IMediaSegmentManager>(),
            sp.GetRequiredService<IIntroOutroSettingsProvider>(),
            sp.GetRequiredService<IntroOutroOperationGate>(),
            sp.GetRequiredService<ILogger<IntroOutroFetchTask>>()));
        serviceCollection.AddSingleton<IntroOutroCleanupService>();
        serviceCollection.AddSingleton<IIntroOutroCleanupService>(sp =>
            sp.GetRequiredService<IntroOutroCleanupService>());

        serviceCollection.AddTransient<StrmDirectRedirectFilter>();
        serviceCollection.Configure<MvcOptions>(options =>
            options.Filters.AddService<StrmDirectRedirectFilter>());

        serviceCollection.AddTransient<SubtitleBlockFilter>();
        serviceCollection.Configure<MvcOptions>(options =>
            options.Filters.AddService<SubtitleBlockFilter>());

        DecorateService<IMediaSourceManager>(
            serviceCollection,
            (sp, inner, ownsInner) => new MediaSourceInterceptor(
                inner,
                sp.GetRequiredService<ILogger<MediaSourceInterceptor>>(),
                sp,
                sp.GetRequiredService<PlaybackPolicyResolver>(),
                sp.GetRequiredService<RemoteSizeService>(),
                sp.GetRequiredService<ILibraryManager>(),
                ownsInner));

        DecorateService<IUserDataManager>(
            serviceCollection,
            (sp, inner, ownsInner) => new PlaybackStateInterceptor(
                inner,
                sp,
                sp.GetRequiredService<ILogger<PlaybackStateInterceptor>>(),
                sp.GetRequiredService<PlaybackPolicyResolver>(),
                ownsInner));
    }

    private static void DecorateService<TService>(
        IServiceCollection serviceCollection,
        Func<IServiceProvider, TService, bool, TService> decoratorFactory)
        where TService : class
    {
        var descriptor = serviceCollection.LastOrDefault(d => d.ServiceType == typeof(TService));
        if (descriptor is null)
        {
            return;
        }

        serviceCollection.Remove(descriptor);
        serviceCollection.Add(new ServiceDescriptor(
            typeof(TService),
            sp => decoratorFactory(sp, CreateInstance<TService>(sp, descriptor, out var ownsInner), ownsInner),
            descriptor.Lifetime));
    }

    private static HttpClient CreateIntroOutroHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    private static TService CreateInstance<TService>(
        IServiceProvider serviceProvider,
        ServiceDescriptor descriptor,
        out bool owned)
        where TService : class
    {
        if (descriptor.ImplementationInstance is TService instance)
        {
            owned = false;
            return instance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            owned = false;
            return (TService)descriptor.ImplementationFactory(serviceProvider);
        }

        if (descriptor.ImplementationType is not null)
        {
            owned = true;
            return (TService)ActivatorUtilities.CreateInstance(serviceProvider, descriptor.ImplementationType);
        }

        throw new InvalidOperationException(
            $"The original {typeof(TService).FullName} registration cannot be resolved.");
    }
}
