using Jellyfin.Plugin.MsxYouTube.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>
/// Entry point Jellyfin loads. It exposes the settings page in the dashboard
/// and gives the rest of the plugin access to the saved configuration.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;

        // First run: create a random access key so the MSX endpoints are not
        // open to anyone who guesses the URL. Saved immediately so it survives restarts.
        if (string.IsNullOrEmpty(Configuration.AccessKey))
        {
            Configuration.AccessKey = Guid.NewGuid().ToString("N");
            SaveConfiguration();
        }
    }

    /// <summary>Lets other classes reach the plugin (and its configuration) statically.</summary>
    public static Plugin? Instance { get; private set; }

    public override string Name => "MSX YouTube";

    public override Guid Id => Guid.Parse("b7e4c1a2-5d3f-4e8a-9c6b-2f1a7d8e9b30");

    public override string Description =>
        "Browse and play YouTube (search, channels, saved playlists) from Media Station X.";

    /// <summary>Registers the embedded settings page for the Jellyfin dashboard.</summary>
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html"
        };
    }
}
