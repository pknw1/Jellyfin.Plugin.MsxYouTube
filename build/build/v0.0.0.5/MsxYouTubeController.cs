using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.MsxYouTube.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>
/// Serves YouTube content to Media Station X as Formatted JSON.
/// MSX only issues GET requests, so "actions" such as saving a channel are GET endpoints
/// that perform the change and return a small confirmation page.
/// </summary>
[ApiController]
[Route("msx/youtube")]
[Produces("application/json")]
public class MsxYouTubeController : ControllerBase, IActionFilter
{
    // MSX's own input page (on-screen keyboard); it calls our URL with {INPUT} replaced.
    private const string InputPluginUrl = "http://msx.benzac.de/interaction/input.html";

    // Guards read-modify-write cycles on the saved channels/playlists.
    private static readonly object ConfigurationLock = new();

    private readonly YouTubeApiClient _youTube;

    public MsxYouTubeController(YouTubeApiClient youTube)
    {
        _youTube = youTube;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    // ---------------------------------------------------------------------
    // Access control: every request must carry ?key=<AccessKey> (if one is set)
    // ---------------------------------------------------------------------

    public void OnActionExecuting(ActionExecutingContext context)
    {
        var expectedKey = Config.AccessKey;
        if (string.IsNullOrEmpty(expectedKey))
        {
            return;
        }

        string providedKey = Request.Query["key"].ToString();
        var keyMatches = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(providedKey),
            Encoding.UTF8.GetBytes(expectedKey));

        if (!keyMatches)
        {
            context.Result = new UnauthorizedResult();
        }
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }

    // ---------------------------------------------------------------------
    // Start page
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/start - the page to open from MSX.</summary>
    [HttpGet("start")]
    public IActionResult Start()
    {
        var tiles = new List<object>
        {
            MenuTile("Search videos", "search", BuildInputAction("search", "q", "Search YouTube videos", ("type", "video"))),
            MenuTile("Search channels", "subscriptions", BuildInputAction("search", "q", "Search YouTube channels", ("type", "channel"))),
            MenuTile("Search playlists", "playlist-play", BuildInputAction("search", "q", "Search YouTube playlists", ("type", "playlist"))),
            MenuTile("My channels", "video-library", ContentAction("channels")),
            MenuTile("My playlists", "queue-music", ContentAction("playlists"))
        };

        return MsxPage("YouTube", tiles);
    }

    // ---------------------------------------------------------------------
    // Search
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/search?type=video|channel|playlist&amp;q=...&amp;pageToken=...</summary>
    [HttpGet("search")]
    public Task<IActionResult> Search(
        [FromQuery] string? type,
        [FromQuery] string? q,
        [FromQuery] string? pageToken,
        CancellationToken cancellationToken) =>
        RunSafelyAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(q))
            {
                return ErrorPage("Nothing to search for.");
            }

            var searchType = (type ?? "video").ToLowerInvariant() switch
            {
                "channel" => YouTubeSearchType.Channel,
                "playlist" => YouTubeSearchType.Playlist,
                _ => YouTubeSearchType.Video
            };

            var page = await _youTube.SearchAsync(searchType, q, pageToken, cancellationToken);

            var tiles = page.Items.Select(item => SearchResultTile(searchType, item)).ToList();
            if (!string.IsNullOrEmpty(page.NextPageToken))
            {
                tiles.Add(NextPageTile(BuildUrl("search", ("type", searchType.ToString().ToLowerInvariant()), ("q", q), ("pageToken", page.NextPageToken))));
            }

            return tiles.Count == 0
                ? ErrorPage($"No {searchType.ToString().ToLowerInvariant()}s found for \"{q}\".")
                : MsxPage($"Results for \"{q}\"", tiles);
        });

    private object SearchResultTile(YouTubeSearchType searchType, YouTubeListItem item) => searchType switch
    {
        YouTubeSearchType.Channel => new
        {
            title = item.Title,
            image = item.ThumbnailUrl,
            action = ContentAction($"channel/{item.Id}", ("name", item.Title), ("thumb", item.ThumbnailUrl))
        },
        YouTubeSearchType.Playlist => new
        {
            title = item.Title,
            titleFooter = item.Subtitle,
            image = item.ThumbnailUrl,
            action = ContentAction($"ytplaylist/{item.Id}", ("name", item.Title))
        },
        _ => VideoTile(item)
    };

    // ---------------------------------------------------------------------
    // Channels (browse + saved "Channel" libraries)
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/channel/{channelId} - the channel's uploads.</summary>
    [HttpGet("channel/{channelId}")]
    public Task<IActionResult> ChannelUploads(
        string channelId,
        [FromQuery] string? name,
        [FromQuery] string? thumb,
        [FromQuery] string? pageToken,
        CancellationToken cancellationToken) =>
        RunSafelyAsync(async () =>
        {
            var uploadsPlaylistId = YouTubeApiClient.UploadsPlaylistIdForChannel(channelId);

            // On the first page, offer to save (or remove) the channel as a library.
            var leadingTiles = new List<object>();
            if (string.IsNullOrEmpty(pageToken))
            {
                var isSaved = Config.SavedChannels.Any(channel => channel.ChannelId == channelId);
                leadingTiles.Add(isSaved
                    ? MenuTile("Remove from my channels", "remove-circle", ContentAction("channels/remove", ("id", channelId)))
                    : MenuTile("Save as channel library", "add-circle", ContentAction("channels/save", ("id", channelId), ("name", name), ("thumb", thumb))));
            }

            return await VideoListPageAsync(
                name ?? "Channel uploads",
                uploadsPlaylistId,
                pageToken,
                leadingTiles,
                nextToken => BuildUrl($"channel/{channelId}", ("name", name), ("thumb", thumb), ("pageToken", nextToken)),
                cancellationToken);
        });

    /// <summary>GET /msx/youtube/channels - the saved "Channel" libraries.</summary>
    [HttpGet("channels")]
    public IActionResult SavedChannels()
    {
        var tiles = Config.SavedChannels
            .Select(channel => (object)new
            {
                title = channel.DisplayName,
                image = channel.ThumbnailUrl,
                action = ContentAction($"channel/{channel.ChannelId}", ("name", channel.DisplayName), ("thumb", channel.ThumbnailUrl))
            })
            .ToList();

        return tiles.Count == 0
            ? ErrorPage("No saved channels yet. Search for a channel and choose \"Save as channel library\".")
            : MsxPage("My channels", tiles);
    }

    /// <summary>GET /msx/youtube/channels/save?id=...&amp;name=...&amp;thumb=...</summary>
    [HttpGet("channels/save")]
    public IActionResult SaveChannel([FromQuery] string id, [FromQuery] string? name, [FromQuery] string? thumb)
    {
        UpdateConfiguration(config =>
        {
            if (config.SavedChannels.All(channel => channel.ChannelId != id))
            {
                config.SavedChannels.Add(new SavedYouTubeChannel
                {
                    ChannelId = id,
                    DisplayName = string.IsNullOrWhiteSpace(name) ? id : name,
                    ThumbnailUrl = thumb ?? string.Empty
                });
            }
        });

        return MsxPage("Channel saved", new List<object>
        {
            MenuTile("Open channel", "play-circle", ContentAction($"channel/{id}", ("name", name), ("thumb", thumb))),
            MenuTile("My channels", "video-library", ContentAction("channels"))
        });
    }

    /// <summary>GET /msx/youtube/channels/remove?id=...</summary>
    [HttpGet("channels/remove")]
    public IActionResult RemoveChannel([FromQuery] string id)
    {
        UpdateConfiguration(config => config.SavedChannels.RemoveAll(channel => channel.ChannelId == id));

        return MsxPage("Channel removed", new List<object>
        {
            MenuTile("My channels", "video-library", ContentAction("channels"))
        });
    }

    // ---------------------------------------------------------------------
    // Public YouTube playlists (found via search)
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/ytplaylist/{playlistId} - videos of a public YouTube playlist.</summary>
    [HttpGet("ytplaylist/{playlistId}")]
    public Task<IActionResult> PublicPlaylist(
        string playlistId,
        [FromQuery] string? name,
        [FromQuery] string? pageToken,
        CancellationToken cancellationToken) =>
        RunSafelyAsync(() => VideoListPageAsync(
            name ?? "Playlist",
            playlistId,
            pageToken,
            new List<object>(),
            nextToken => BuildUrl($"ytplaylist/{playlistId}", ("name", name), ("pageToken", nextToken)),
            cancellationToken));

    // ---------------------------------------------------------------------
    // Saved playlists (user-made lists of YouTube links)
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/playlists - the user's saved playlists.</summary>
    [HttpGet("playlists")]
    public IActionResult SavedPlaylists()
    {
        var tiles = new List<object>
        {
            MenuTile("New playlist", "playlist-add", BuildInputAction("playlists/create", "name", "Name for the new playlist"))
        };

        tiles.AddRange(Config.SavedPlaylists.Select(playlist => (object)new
        {
            title = playlist.Name,
            titleFooter = $"{playlist.Videos.Count} video(s)",
            icon = "playlist-play",
            action = ContentAction($"myplaylist/{playlist.Id}")
        }));

        return MsxPage("My playlists", tiles);
    }

    /// <summary>GET /msx/youtube/playlists/create?name=...</summary>
    [HttpGet("playlists/create")]
    public IActionResult CreatePlaylist([FromQuery] string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ErrorPage("A playlist needs a name.");
        }

        var newPlaylistId = Guid.NewGuid().ToString("N");
        UpdateConfiguration(config => config.SavedPlaylists.Add(new SavedYouTubePlaylist
        {
            Id = newPlaylistId,
            Name = name.Trim()
        }));

        return SavedPlaylistPage(newPlaylistId, manageMode: false);
    }

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}?manage=true</summary>
    [HttpGet("myplaylist/{playlistId}")]
    public IActionResult SavedPlaylist(string playlistId, [FromQuery] bool manage = false) =>
        SavedPlaylistPage(playlistId, manage);

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}/add?input=LINK_OR_ID</summary>
    [HttpGet("myplaylist/{playlistId}/add")]
    public Task<IActionResult> AddVideoToPlaylist(
        string playlistId,
        [FromQuery] string? input,
        CancellationToken cancellationToken) =>
        RunSafelyAsync(async () =>
        {
            var videoId = string.IsNullOrWhiteSpace(input) ? null : YouTubeApiClient.ExtractVideoId(input);
            if (videoId is null)
            {
                return ErrorPage("Could not find a YouTube video ID in that link.");
            }

            var video = await _youTube.GetVideoAsync(videoId, cancellationToken);
            if (video is null)
            {
                return ErrorPage("That video was not found (it may be private or removed).");
            }

            UpdateConfiguration(config =>
            {
                var playlist = config.SavedPlaylists.FirstOrDefault(p => p.Id == playlistId);
                if (playlist is not null && playlist.Videos.All(v => v.VideoId != video.Id))
                {
                    playlist.Videos.Add(new SavedYouTubeVideo
                    {
                        VideoId = video.Id,
                        Title = video.Title,
                        ThumbnailUrl = video.ThumbnailUrl
                    });
                }
            });

            return SavedPlaylistPage(playlistId, manageMode: false);
        });

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}/remove?video=VIDEO_ID</summary>
    [HttpGet("myplaylist/{playlistId}/remove")]
    public IActionResult RemoveVideoFromPlaylist(string playlistId, [FromQuery] string video)
    {
        UpdateConfiguration(config =>
            config.SavedPlaylists.FirstOrDefault(p => p.Id == playlistId)?.Videos.RemoveAll(v => v.VideoId == video));

        return SavedPlaylistPage(playlistId, manageMode: true);
    }

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}/delete</summary>
    [HttpGet("myplaylist/{playlistId}/delete")]
    public IActionResult DeletePlaylist(string playlistId)
    {
        UpdateConfiguration(config => config.SavedPlaylists.RemoveAll(p => p.Id == playlistId));
        return SavedPlaylists();
    }

    private IActionResult SavedPlaylistPage(string playlistId, bool manageMode)
    {
        SavedYouTubePlaylist? playlist;
        List<SavedYouTubeVideo> videos;
        lock (ConfigurationLock)
        {
            playlist = Config.SavedPlaylists.FirstOrDefault(p => p.Id == playlistId);
            videos = playlist?.Videos.ToList() ?? new List<SavedYouTubeVideo>();
        }

        if (playlist is null)
        {
            return ErrorPage("That playlist no longer exists.");
        }

        var tiles = new List<object>();

        if (manageMode)
        {
            // In manage mode, selecting a video removes it from the playlist.
            tiles.Add(MenuTile("Done", "check", ContentAction($"myplaylist/{playlistId}")));
            tiles.Add(MenuTile("Delete this playlist", "delete", ContentAction($"myplaylist/{playlistId}/delete")));
            tiles.AddRange(videos.Select(video => (object)new
            {
                title = $"Remove: {video.Title}",
                image = video.ThumbnailUrl,
                action = ContentAction($"myplaylist/{playlistId}/remove", ("video", video.VideoId))
            }));

            return MsxPage($"Edit {playlist.Name}", tiles);
        }

        tiles.Add(MenuTile("Add video link", "add", BuildInputAction($"myplaylist/{playlistId}/add", "input", "Paste a YouTube link")));
        tiles.Add(MenuTile("Edit playlist", "edit", ContentAction($"myplaylist/{playlistId}", ("manage", "true"))));
        tiles.AddRange(videos.Select(video => VideoTile(new YouTubeListItem(video.VideoId, video.Title, video.ThumbnailUrl, string.Empty))));

        return MsxPage(playlist.Name, tiles);
    }

    // ---------------------------------------------------------------------
    // Shared page building
    // ---------------------------------------------------------------------

    /// <summary>Builds a page of video tiles from a YouTube playlist, with optional "Next page" tile.</summary>
    private async Task<IActionResult> VideoListPageAsync(
        string headline,
        string playlistId,
        string? pageToken,
        List<object> leadingTiles,
        Func<string, string> buildNextPageUrl,
        CancellationToken cancellationToken)
    {
        var page = await _youTube.GetPlaylistVideosAsync(playlistId, pageToken, cancellationToken);

        var tiles = new List<object>(leadingTiles);
        tiles.AddRange(page.Items.Select(VideoTile));

        if (!string.IsNullOrEmpty(page.NextPageToken))
        {
            tiles.Add(NextPageTile(buildNextPageUrl(page.NextPageToken)));
        }

        return MsxPage(headline, tiles);
    }

    /// <summary>A tile that plays a video through MSX's YouTube iframe player plugin.</summary>
    private object VideoTile(YouTubeListItem video) => new
    {
        title = video.Title,
        titleFooter = video.Subtitle,
        image = video.ThumbnailUrl,
        playerLabel = video.Title,
        action = $"video:plugin:{Config.PlayerPluginUrl}?id={Uri.EscapeDataString(video.Id)}"
    };

    private static object MenuTile(string title, string icon, string action) => new { title, icon, action };

    private object NextPageTile(string nextPageUrl) =>
        MenuTile("Next page", "navigate-next", $"content:{nextPageUrl}");

    /// <summary>Wraps tiles in MSX Formatted JSON for a content page.</summary>
    private IActionResult MsxPage(string headline, List<object> items) => Ok(new
    {
        type = "list",
        headline,
        template = new { type = "separate", layout = "0,0,4,3", color = "msx-glass" },
        items
    });

    /// <summary>Shows a message as a single tile that returns to the start page.</summary>
    private IActionResult ErrorPage(string message) => MsxPage("YouTube", new List<object>
    {
        MenuTile(message, "info", ContentAction("start"))
    });

    /// <summary>Runs a handler and turns expected failures into a readable MSX page instead of an HTTP error.</summary>
    private async Task<IActionResult> RunSafelyAsync(Func<Task<IActionResult>> handler)
    {
        try
        {
            return await handler();
        }
        catch (InvalidOperationException problem)
        {
            return ErrorPage(problem.Message);
        }
        catch (HttpRequestException youTubeError)
        {
            return ErrorPage($"YouTube request failed ({(int?)youTubeError.StatusCode}). Check the API key and daily quota.");
        }
    }

    // ---------------------------------------------------------------------
    // URL and action helpers
    // ---------------------------------------------------------------------

    private string ServerBaseUrl => $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

    /// <summary>Builds an absolute URL to one of our endpoints, appending the access key.</summary>
    private string BuildUrl(string path, params (string Name, string? Value)[] queryParameters)
    {
        var queryParts = new List<string>();
        foreach (var (name, value) in queryParameters)
        {
            if (!string.IsNullOrEmpty(value))
            {
                queryParts.Add($"{name}={Uri.EscapeDataString(value)}");
            }
        }

        if (!string.IsNullOrEmpty(Config.AccessKey))
        {
            queryParts.Add($"key={Uri.EscapeDataString(Config.AccessKey)}");
        }

        var queryString = queryParts.Count > 0 ? "?" + string.Join("&", queryParts) : string.Empty;
        return $"{ServerBaseUrl}/msx/youtube/{path}{queryString}";
    }

    /// <summary>An MSX action that loads one of our pages: "content:{url}".</summary>
    private string ContentAction(string path, params (string Name, string? Value)[] queryParameters) =>
        $"content:{BuildUrl(path, queryParameters)}";

    /// <summary>
    /// An MSX action that opens MSX's on-screen keyboard page and then calls our endpoint,
    /// replacing {INPUT} in the URL with whatever the user typed.
    /// </summary>
    private string BuildInputAction(
        string path,
        string inputParameterName,
        string headline,
        params (string Name, string? Value)[] fixedParameters)
    {
        var url = BuildUrl(path, fixedParameters);
        var separator = url.Contains('?') ? "&" : "?";
        return $"content:request:interaction:{url}{separator}{inputParameterName}={{INPUT}}|search|en|{headline}@{InputPluginUrl}";
    }

    /// <summary>Applies a change to the saved channels/playlists and persists it.</summary>
    private static void UpdateConfiguration(Action<PluginConfiguration> change)
    {
        lock (ConfigurationLock)
        {
            change(Config);
            Plugin.Instance!.SaveConfiguration();
        }
    }
}
