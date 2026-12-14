namespace Jellyfin.Plugin.MsxYouTube.Configuration;

/// <summary>
/// One user's own settings. Everything here belongs to a single Jellyfin user.
/// </summary>
public class UserSettings
{
    /// <summary>The user's own YouTube Data API v3 key. Never sent back to the browser in full.</summary>
    public string YouTubeApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Secret in the user's MSX addresses (?key=...). It identifies WHICH user a request is for, because
    /// Media Station X cannot send a Jellyfin login. Treat it like a password.
    /// </summary>
    public string AccessKey { get; set; } = string.Empty;

    /// <summary>MSX page that plays a YouTube video in an iframe (takes "?id=VIDEO_ID").</summary>
    public string PlayerPluginUrl { get; set; } = string.Empty;

    /// <summary>Address of the MSX web app used for playback inside Jellyfin.</summary>
    public string MsxWebAppUrl { get; set; } = string.Empty;

    /// <summary>How many results to request per page (1-50).</summary>
    public int ResultsPerPage { get; set; } = 24;
}

/// <summary>
/// Everything stored for one Jellyfin user. Saved to its own file, named after the user's ID,
/// so users never see or change each other's data:
/// Settings, SavedChannels, SavedPlaylists (each playlist holds its videos).
/// </summary>
public class UserData
{
    public UserSettings Settings { get; set; } = new();

    public List<SavedYouTubeChannel> SavedChannels { get; set; } = new();

    public List<SavedYouTubePlaylist> SavedPlaylists { get; set; } = new();
}

/// <summary>
/// What a user may change about their own settings. A null value means "leave as it is".
/// (An empty API key means "remove my key".)
/// </summary>
public class UserSettingsUpdate
{
    public string? YouTubeApiKey { get; set; }

    public string? PlayerPluginUrl { get; set; }

    public string? MsxWebAppUrl { get; set; }

    public int? ResultsPerPage { get; set; }
}
