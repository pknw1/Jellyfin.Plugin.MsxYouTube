using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>
/// Jellyfin finds this class automatically at startup. It registers our
/// YouTube client so the controller can receive it through its constructor.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Singleton so the in-memory response cache is shared between requests.
        serviceCollection.AddSingleton<YouTubeApiClient>();

        // One store for everyone: it keeps each user's data in a separate file.
        serviceCollection.AddSingleton<UserDataStore>();
    }
}
