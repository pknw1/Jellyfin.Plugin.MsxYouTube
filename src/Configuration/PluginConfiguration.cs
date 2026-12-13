using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MsxYouTube.Configuration;

/// <summary>A YouTube channel saved as a "Channel" library.</summary>
public class SavedYouTubeChannel
{
    public string ChannelId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string ThumbnailUrl { get; set; } = string.Empty;
}

/// <summary>A single YouTube video stored inside a saved playlist.</summary>
public class SavedYouTubeVideo
{
    public string VideoId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string ThumbnailUrl { get; set; } = string.Empty;

    /// <summary>The uploading channel; empty for videos saved before this was recorded.</summary>
    public string ChannelId { get; set; } = string.Empty;

    public string ChannelTitle { get; set; } = string.Empty;
}

/// <summary>A user-made playlist of YouTube video links.</summary>
public class SavedYouTubePlaylist
{
    /// <summary>Plugin-generated ID (not a YouTube ID).</summary>
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public List<SavedYouTubeVideo> Videos { get; set; } = new();
}

/// <summary>
/// Everything the plugin stores. Jellyfin writes this to an XML file in its
/// plugin configuration folder and the dashboard settings page edits it.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>YouTube Data API v3 key. Only ever used server-side.</summary>
    public string YouTubeApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Secret that must be passed as "?key=..." to every MSX endpoint.
    /// Generated automatically on first run; clear it to disable the check.
    /// </summary>
    public string AccessKey { get; set; } = string.Empty;

    /// <summary>
    /// MSX page that plays a YouTube video in an iframe (takes "?id=VIDEO_ID").
    /// Defaults to the player hosted by Media Station X; point it at your own copy if you prefer.
    /// </summary>
    public string PlayerPluginUrl { get; set; } = "https://msx.benzac.de/plugins/youtube.html";

    /// <summary>
    /// Address of the MSX web app. The in-Jellyfin browser plays videos by loading this in an iframe
    /// with a tiny MSX "pages" definition that runs the player page.
    /// </summary>
    public string MsxWebAppUrl { get; set; } = "https://msx.benzac.de";

    /// <summary>
    /// When true, a "YouTube (MSX)" entry is added to Jellyfin's side menu that opens the
    /// in-browser version of the pages. Off by default.
    /// </summary>
    public bool ShowSidebarEntry { get; set; }

    /// <summary>How many results to request per page (1-50).</summary>
    public int ResultsPerPage { get; set; } = 24;

    /// <summary>How long YouTube responses are cached to protect the daily quota.</summary>
    public int CacheMinutes { get; set; } = 15;

    public List<SavedYouTubeChannel> SavedChannels { get; set; } = new();

    public List<SavedYouTubePlaylist> SavedPlaylists { get; set; } = new();
}
