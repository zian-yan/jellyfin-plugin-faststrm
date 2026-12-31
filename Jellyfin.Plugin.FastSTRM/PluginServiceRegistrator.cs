using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using FastSTRM.AccessControl;
using FastSTRM.Common;
using FastSTRM.IntroOutro;
using FastSTRM.Playback;
using FastSTRM.Privacy;
using FastSTRM.Probing;
using FastSTRM.Probing.Iso;
using FastSTRM.Ratings.Core;
using FastSTRM.Ratings.Sources;
using FastSTRM.Web;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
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
        RatingsHostInfo.Initialize(applicationHost);
        serviceCollection.AddHttpContextAccessor();
        serviceCollection.AddSingleton<IAccessControlConfigurationProvider, PluginAccessControlConfigurationProvider>();
        serviceCollection.AddSingleton<IStrmPathPrivacyConfigurationProvider, PluginStrmPathPrivacyConfigurationProvider>();
        serviceCollection.AddSingleton<IStartupFilter, AccessControlStartupFilter>();
        serviceCollection.AddSingleton<IStartupFilter, WebDetailCardInjectionStartupFilter>();

        serviceCollection.AddSingleton<RatingsHttp>();
        serviceCollection.AddSingleton<WikidataHelper>();
        serviceCollection.AddSingleton(sp => new RatingCache(
            sp.GetService<IApplicationPaths>(),
            sp.GetRequiredService<ILogger<RatingCache>>()));
        serviceCollection.AddSingleton<SourceHealth>();
        serviceCollection.AddSingleton<RequestThrottle>();
        serviceCollection.AddSingleton<RatingAggregator>();

        serviceCollection.AddSingleton(sp => new RemoteSizeService(
            sp.GetRequiredService<ILibraryManager>(),
            sp.GetRequiredService<ILogger<RemoteSizeService>>()));

        serviceCollection.AddSingleton<ProbeService>();
        serviceCollection.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ProbeService>());
        serviceCollection.AddSingleton<IsoMediaProbeService>();
        serviceCollection.AddSingleton<StreamInfoWriteService>();

        serviceCollection.AddSingleton<PlaybackPolicyResolver>();
        serviceCollection.AddSingleton(sp => new LogThrottle(8192, TimeSpan.FromMinutes(5)));
        serviceCollection.AddKeyedSingleton(
            StrmDirectRedirectFilter.SkipLogThrottleKey,
            (_, _) => new LogThrottle(StrmDirectRedirectFilter.LogCapacity, TimeSpan.FromMinutes(5)));

        serviceCollection.AddSingleton<IIntroOutroSettingsProvider, PluginIntroOutroSettingsProvider>();
        serviceCollection.AddSingleton<IntroOutroClearContext>();
        serviceCollection.AddSingleton<IntroOutroFetchContext>();
        serviceCollection.AddSingleton<IntroOutroOperationGate>();
        serviceCollection.AddSingleton<IntroOutroSourceQuota>();
        serviceCollection.AddSingleton<IIntroOutroSource>(sp => new TheIntroDbSource(
            CreateIntroOutroHttpClient(),
            sp.GetRequiredService<ILogger<TheIntroDbSource>>()));
        serviceCollection.AddSingleton<IIntroOutroSource>(sp => new TheOtherDbSource(
            CreateIntroOutroHttpClient(),
            sp.GetRequiredService<ILogger<TheOtherDbSource>>()));
        serviceCollection.AddSingleton<IIntroOutroSource>(sp => new IntroDbSource(
            CreateIntroOutroHttpClient(),
            sp.GetRequiredService<ILogger<IntroDbSource>>()));
        serviceCollection.AddSingleton<IntroOutroFetchCoordinator>();
        serviceCollection.AddSingleton<IntroOutroSegmentProvider>();
        serviceCollection.AddSingleton<IMediaSegmentProvider>(sp =>
            sp.GetRequiredService<IntroOutroSegmentProvider>());
        serviceCollection.AddSingleton<IntroOutroCleanupService>();
        serviceCollection.AddSingleton<IHostedService>(sp =>
            sp.GetRequiredService<IntroOutroCleanupService>());
        serviceCollection.AddSingleton<IIntroOutroCleanupService>(sp =>
            sp.GetRequiredService<IntroOutroCleanupService>());

        serviceCollection.AddTransient(sp => new StrmDirectRedirectFilter(
            sp.GetRequiredService<ILibraryManager>(),
            sp.GetRequiredService<IAuthorizationContext>(),
            sp.GetRequiredService<RemoteSizeService>(),
            sp.GetRequiredService<LogThrottle>(),
            sp.GetRequiredKeyedService<LogThrottle>(StrmDirectRedirectFilter.SkipLogThrottleKey),
            sp.GetRequiredService<ILogger<StrmDirectRedirectFilter>>()));
        serviceCollection.Configure<MvcOptions>(options =>
            options.Filters.AddService<StrmDirectRedirectFilter>());

        serviceCollection.AddTransient<SubtitleBlockFilter>();
        serviceCollection.Configure<MvcOptions>(options =>
            options.Filters.AddService<SubtitleBlockFilter>());

        serviceCollection.AddTransient<StrmPathPrivacyResultFilter>();
        serviceCollection.Configure<MvcOptions>(options =>
            options.Filters.AddService<StrmPathPrivacyResultFilter>());

        DecorateService<IMediaSourceManager>(
            serviceCollection,
            (sp, inner) => new MediaSourceInterceptor(
                inner,
                sp.GetRequiredService<ILogger<MediaSourceInterceptor>>(),
                sp,
                sp.GetRequiredService<PlaybackPolicyResolver>(),
                sp.GetRequiredService<RemoteSizeService>(),
                sp.GetRequiredService<ILibraryManager>(),
                disposeInner: false));

        DecorateService<IUserDataManager>(
            serviceCollection,
            (sp, inner) => new PlaybackStateInterceptor(
                inner,
                sp,
                sp.GetRequiredService<ILogger<PlaybackStateInterceptor>>(),
                sp.GetRequiredService<PlaybackPolicyResolver>(),
                disposeInner: false));
    }

    private static void DecorateService<TService>(
        IServiceCollection serviceCollection,
        Func<IServiceProvider, TService, TService> decoratorFactory)
        where TService : class
    {
        var descriptor = serviceCollection.LastOrDefault(d => d.ServiceType == typeof(TService));
        if (descriptor is null)
        {
            return;
        }

        if (descriptor.IsKeyedService)
        {
            throw new InvalidOperationException(
                $"The {typeof(TService).FullName} registration is keyed and cannot be decorated safely.");
        }

        // Keep the original registration in the container under a private key.
        // That lets the container own and dispose the real service exactly once;
        // the decorator always borrows it and must not dispose it itself.
        var originalKey = new object();
        ServiceDescriptor original = descriptor.ImplementationInstance is not null
            ? new ServiceDescriptor(typeof(TService), originalKey, descriptor.ImplementationInstance)
            : descriptor.ImplementationFactory is not null
                ? new ServiceDescriptor(
                    typeof(TService),
                    originalKey,
                    (sp, _) => descriptor.ImplementationFactory(sp),
                    descriptor.Lifetime)
                : new ServiceDescriptor(
                    typeof(TService),
                    originalKey,
                    descriptor.ImplementationType
                        ?? throw new InvalidOperationException($"The original {typeof(TService).FullName} registration cannot be resolved."),
                    descriptor.Lifetime);

        serviceCollection.Remove(descriptor);
        serviceCollection.Add(original);
        serviceCollection.Add(new ServiceDescriptor(
            typeof(TService),
            sp => decoratorFactory(sp, sp.GetRequiredKeyedService<TService>(originalKey)),
            descriptor.Lifetime));
    }

    private static HttpClient CreateIntroOutroHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            AllowAutoRedirect = false
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

}
