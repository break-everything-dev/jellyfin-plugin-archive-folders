using Jellyfin.Plugin.ArchiveFolders.Archives;
using Jellyfin.Plugin.ArchiveFolders.Library;
using Jellyfin.Plugin.ArchiveFolders.Serving;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.ArchiveFolders;

/// <summary>Registers the plugin's services (R6.4). Resolvers, ignore rules, providers and scan tasks are discovered by the server itself.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<PluginContext>();
        serviceCollection.AddSingleton<ModeService>();
        serviceCollection.AddSingleton<Notices>();
        serviceCollection.AddSingleton<Features.FeatureGuard>();
        serviceCollection.AddSingleton<Features.MemoryReturn>();
        serviceCollection.AddHostedService(s => s.GetRequiredService<Features.MemoryReturn>());
        serviceCollection.AddSingleton<Features.ImageWorkGate>();
        serviceCollection.AddSingleton<Api.RefreshActivity>();
        serviceCollection.AddHostedService(s => s.GetRequiredService<Api.RefreshActivity>());
        serviceCollection.AddSingleton<Features.ArchiveImages>();
        serviceCollection.AddSingleton<Features.ArchiveTrickplay>();
        serviceCollection.AddSingleton<Features.ArchiveNfo>();
        serviceCollection.AddSingleton<ArchiveService>();
        serviceCollection.AddSingleton<ArchiveSync>();
        serviceCollection.AddSingleton<LoopbackServer>();
        serviceCollection.AddHostedService(s => s.GetRequiredService<LoopbackServer>());
        serviceCollection.AddHostedService<ArchiveLifecycle>();
        serviceCollection.AddSingleton<Full.FullModeService>();
        serviceCollection.AddHostedService(s => s.GetRequiredService<Full.FullModeService>());
        serviceCollection.AddSingleton<ArchiveDownloads>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<ArchiveDownloads>());
    }
}
