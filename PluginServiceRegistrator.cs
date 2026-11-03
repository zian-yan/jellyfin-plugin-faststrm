using System;
using System.Linq;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FastSTRM;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ProbeService>();
        serviceCollection.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ProbeService>());

        DecorateService<IMediaSourceManager>(
            serviceCollection,
            (sp, inner, ownsInner) => new MediaSourceInterceptor(
                inner,
                sp.GetRequiredService<ILogger<MediaSourceInterceptor>>(),
                sp,
                ownsInner));

        DecorateService<IUserDataManager>(
            serviceCollection,
            (sp, inner, ownsInner) => new PlaybackStateInterceptor(
                inner,
                sp,
                sp.GetRequiredService<ILogger<PlaybackStateInterceptor>>(),
                ownsInner));
    }

    private static void DecorateService<TService>(
        IServiceCollection serviceCollection,
        Func<IServiceProvider, TService, bool, TService> decoratorFactory)
        where TService : class
    {
        var descriptor = serviceCollection.FirstOrDefault(d => d.ServiceType == typeof(TService));
        if (descriptor is null)
        {
            return;
        }

        serviceCollection.Remove(descriptor);
        serviceCollection.Add(new ServiceDescriptor(
            typeof(TService),
            sp =>
            {
                var (inner, ownsInner) = CreateInstance<TService>(sp, descriptor);
                return decoratorFactory(sp, inner, ownsInner);
            },
            descriptor.Lifetime));
    }

    private static (TService Instance, bool Owned) CreateInstance<TService>(
        IServiceProvider serviceProvider,
        ServiceDescriptor descriptor)
        where TService : class
    {
        if (descriptor.ImplementationInstance is TService instance)
        {
            return (instance, false);
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return ((TService)descriptor.ImplementationFactory(serviceProvider), false);
        }

        if (descriptor.ImplementationType is not null)
        {
            return (
                (TService)ActivatorUtilities.CreateInstance(serviceProvider, descriptor.ImplementationType),
                true);
        }

        throw new InvalidOperationException(
            $"The original {typeof(TService).FullName} registration cannot be resolved.");
    }
}
