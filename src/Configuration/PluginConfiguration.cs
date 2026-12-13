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
/// The server-wide (administrator) settings, stored by Jellyfin as XML.
/// Each user's own settings, channels and playlists are NOT here: they live in per-user files
/// (see <see cref="UserData"/> and <see cref="UserDataStore"/>).
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // ---- Server-wide settings -------------------------------------------------

    /// <summary>When true, a "YouTube (MSX)" entry is added to Jellyfin's side menu.</summary>
    public bool ShowSidebarEntry { get; set; }

    /// <summary>How long YouTube responses are cached. Shared by all users (the data is public).</summary>
    public int CacheMinutes { get; set; } = 15;

    /// <summary>
    /// Optional YouTube API key used by people who have not set their own. Everyone using it
    /// shares one daily quota, so leave it empty if each user should bring their own key.
    /// </summary>
    public string SharedYouTubeApiKey { get; set; } = string.Empty;

    // ---- Defaults copied into each new user's settings -------------------------

    /// <summary>MSX page that plays a YouTube video in an iframe (takes "?id=VIDEO_ID").</summary>
    public string PlayerPluginUrl { get; set; } = "https://msx.benzac.de/plugins/youtube.html";

    /// <summary>Address of the MSX web app used for playback inside Jellyfin.</summary>
    public string MsxWebAppUrl { get; set; } = "https://msx.benzac.de";

    /// <summary>How many results to request per page (1-50).</summary>
    public int ResultsPerPage { get; set; } = 24;

    // ---- Legacy single-user data ------------------------------------------------
    // Before the plugin became multi-user, one API key, access key, channel list and playlist list were
    // stored here. They are still read from the old settings file so an administrator can hand them to a
    // user once; after that they are emptied. Nothing else reads or writes them.

    public string YouTubeApiKey { get; set; } = string.Empty;

    public string AccessKey { get; set; } = string.Empty;

    public List<SavedYouTubeChannel> SavedChannels { get; set; } = new();

    public List<SavedYouTubePlaylist> SavedPlaylists { get; set; } = new();
}
