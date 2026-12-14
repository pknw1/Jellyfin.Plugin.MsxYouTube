
using System;
using System.Collections.Generic;

using Jellyfin.Plugin.MsxYouTube.Configuration;
using Jellyfin.Plugin.MsxYouTube.HomeSections;

using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>
/// Entry point Jellyfin loads.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(
        IApplicationPaths applicationPaths,
        IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;

        // Register YouTube with Home Screen Sections.
        RegisterHomeSection();
    }

    /// <summary>
    /// Lets other classes reach the plugin.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    public override string Name => "MSX YouTube";

    public override Guid Id =>
        Guid.Parse("b7e4c1a2-5d3f-4e8a-9c6b-2f1a7d8e9b30");

    public override string Description =>
        "Browse and play YouTube (search, channels, saved playlists) from Media Station X.";

    /// <summary>
    /// Registers the YouTube section with Home Screen Sections.
    /// </summary>
    private void RegisterHomeSection()
    {
        try
        {
            bool registered = YouTubeHomeSection.Register();

            if (registered)
            {
                Console.WriteLine(
                    "[MSX YouTube] Home Screen Section registered.");
            }
            else
            {
                Console.WriteLine(
                    "[MSX YouTube] Home Screen Sections plugin not found or registration failed.");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"[MSX YouTube] Home section registration error: {ex.Message}");
        }
    }

    /// <summary>
    /// Registers the settings page and YouTube browser page.
    /// </summary>
    public IEnumerable<PluginPageInfo> GetPages()
    {
        // Settings page.
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath =
                $"{GetType().Namespace}.Configuration.configPage.html"
        };

        // YouTube browser page.
        yield return new PluginPageInfo
        {
            Name = "MsxYouTubeBrowser",
            DisplayName = "YouTube (MSX)",
            EmbeddedResourcePath =
                $"{GetType().Namespace}.Configuration.youtubePage.html",
            EnableInMainMenu = Configuration.ShowSidebarEntry,
            MenuSection = "server",
            MenuIcon = "smart_display"
        };
    }
}
