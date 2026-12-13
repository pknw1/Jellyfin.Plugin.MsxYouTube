using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.MsxYouTube.Configuration;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>
/// Serves YouTube content as MSX Formatted JSON. The same endpoints feed both Media Station X
/// and the in-Jellyfin browser page (which renders this JSON itself).
/// MSX only issues GET requests, so "actions" such as saving a channel are GET endpoints
/// that perform the change and return a small confirmation page.
/// </summary>
[ApiController]
[Route("msx/youtube")]
[Produces("application/json")]
public class MsxYouTubeController : ControllerBase, IAsyncActionFilter
{
    // MSX's own input page (on-screen keyboard); it calls our URL with {INPUT} replaced.
    private const string InputPluginUrl = "https://msx.benzac.de/interaction/input.html";

    // When a keyword filter is active, scan up to this many YouTube pages to fill one result page.
    private const int MaxPagesScannedWhenFiltering = 5;

    // Guards read-modify-write cycles on the saved channels/playlists.
    private static readonly object ConfigurationLock = new();

    // "Play all" sessions: a random ID maps to the list of video IDs to play in order.
    private const int MaxPlaySessionVideos = 200;
    private static readonly TimeSpan PlaySessionLifetime = TimeSpan.FromHours(12);

    private readonly YouTubeApiClient _youTube;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly IMemoryCache _memoryCache;

    // True when this request was authorised with the access key, so links we generate must carry it too.
    // (Requests from a logged-in Jellyfin user need no key, and get links without one.)
    private bool _linksNeedAccessKey;

    public MsxYouTubeController(
        YouTubeApiClient youTube,
        IAuthorizationContext authorizationContext,
        IMemoryCache memoryCache)
    {
        _youTube = youTube;
        _authorizationContext = authorizationContext;
        _memoryCache = memoryCache;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    // ---------------------------------------------------------------------
    // Access control: a valid ?key=<AccessKey>, OR a logged-in Jellyfin user
    // ---------------------------------------------------------------------

    // [NonAction] stops MVC from treating this public filter method as a routable action
    // (which caused the "more than one parameter bound from body" startup error).
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        // The static web UI files hold no data and are opened by a plain browser navigation (for example
        // in an iframe), which carries no credentials. They are marked [AllowAnonymous]; the data
        // endpoints they call still check the key or the Jellyfin login.
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            await next();
            return;
        }

        var expectedKey = Config.AccessKey;

        // No access key configured: the endpoints are open, as the settings page warns.
        if (string.IsNullOrEmpty(expectedKey))
        {
            _linksNeedAccessKey = false;
            await next();
            return;
        }

        string providedKey = Request.Query["key"].ToString();
        var keyMatches = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(providedKey),
            Encoding.UTF8.GetBytes(expectedKey));

        if (keyMatches)
        {
            _linksNeedAccessKey = true;
            await next();
            return;
        }

        if (await IsJellyfinUserAuthenticatedAsync())
        {
            _linksNeedAccessKey = false;
            await next();
            return;
        }

        context.Result = new UnauthorizedResult();
    }

    private async Task<bool> IsJellyfinUserAuthenticatedAsync()
    {
        try
        {
            var authorizationInfo = await _authorizationContext.GetAuthorizationInfo(Request.HttpContext);
            return authorizationInfo.IsAuthenticated;
        }
        catch (Exception)
        {
            // An invalid or expired token can throw; treat that as "not logged in".
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // Start page
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/start - the page to open from MSX or the Jellyfin browser.</summary>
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

    /// <summary>GET /msx/youtube/menu- the page to open from MSX or the Jellyfin browser.</summary>
    [HttpGet("menu")]
    public IActionResult Menu()
    {
        var tiles = new List<object>
        {
            MenuItem("My channels", "video-library", "https://notflix.pknw1.co.uk/msx/youtube/channels?key=d9f13037e9f4447bbe3286b9a58e1632"),
            MenuItem("My playlists", "queue-music", "https://notflix.pknw1.co.uk/msx/youtube/playlists?key=d9f13037e9f4447bbe3286b9a58e1632"),
	    MenuSeparator("Settings", "settings", "separator")
        };

        return MsxMenu("YouTube", tiles);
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
        [FromQuery] VideoFilterQuery filterQuery,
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
            var typeName = searchType.ToString().ToLowerInvariant();

            // Keyword filters only make sense for lists of videos. A search costs 100 quota units,
            // so when filtering we only look at one page of results at a time.
            var isVideoSearch = searchType == YouTubeSearchType.Video;
            var filter = isVideoSearch ? filterQuery.ToFilter() : VideoTitleFilter.None;

            var page = await GetFilteredPageAsync(
                token => _youTube.SearchAsync(searchType, q, token, cancellationToken),
                filter,
                pageToken,
                maxPagesToScan: 1);

            if (page.Items.Count == 0 && !filter.IsActive)
            {
                return ErrorPage($"No {typeName}s found for \"{q}\".");
            }

            var tiles = new List<object>();
            if (isVideoSearch && string.IsNullOrEmpty(pageToken))
            {
                tiles.AddRange(BuildFilterTiles("search", filter, ("type", typeName), ("q", q)));
            }

            tiles.AddRange(page.Items.Select(item => SearchResultTile(searchType, item)));

            if (!string.IsNullOrEmpty(page.NextPageToken))
            {
                var nextPageParameters = new (string Name, string? Value)[] { ("type", typeName), ("q", q) }
                    .Concat(filter.ToQueryParameters())
                    .Append(("pageToken", page.NextPageToken))
                    .ToArray();
                tiles.Add(NextPageTile(BuildUrl("search", nextPageParameters)));
            }

            return MsxPage(FilteredHeadline($"Results for \"{q}\"", filter), tiles);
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
        [FromQuery] VideoFilterQuery filterQuery,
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
                $"channel/{channelId}",
                new (string Name, string? Value)[] { ("name", name), ("thumb", thumb) },
                filterQuery.ToFilter(),
                pageToken,
                leadingTiles,
                cancellationToken,
                defaultChannelId: channelId);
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
        [FromQuery] VideoFilterQuery filterQuery,
        CancellationToken cancellationToken) =>
        RunSafelyAsync(() => VideoListPageAsync(
            name ?? "Playlist",
            playlistId,
            $"ytplaylist/{playlistId}",
            new (string Name, string? Value)[] { ("name", name) },
            filterQuery.ToFilter(),
            pageToken,
            new List<object>(),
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

        return SavedPlaylistPage(newPlaylistId, manageMode: false, VideoTitleFilter.None);
    }

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}?manage=true</summary>
    [HttpGet("myplaylist/{playlistId}")]
    public IActionResult SavedPlaylist(
        string playlistId,
        [FromQuery] VideoFilterQuery filterQuery,
        [FromQuery] bool manage = false) =>
        SavedPlaylistPage(playlistId, manage, filterQuery.ToFilter());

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
                        ThumbnailUrl = video.ThumbnailUrl,
                        ChannelId = video.ChannelId,
                        ChannelTitle = video.Subtitle
                    });
                }
            });

            return SavedPlaylistPage(playlistId, manageMode: false, VideoTitleFilter.None);
        });

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}/remove?video=VIDEO_ID</summary>
    [HttpGet("myplaylist/{playlistId}/remove")]
    public IActionResult RemoveVideoFromPlaylist(string playlistId, [FromQuery] string video)
    {
        UpdateConfiguration(config =>
            config.SavedPlaylists.FirstOrDefault(p => p.Id == playlistId)?.Videos.RemoveAll(v => v.VideoId == video));

        return SavedPlaylistPage(playlistId, manageMode: true, VideoTitleFilter.None);
    }

    /// <summary>GET /msx/youtube/myplaylist/{playlistId}/delete</summary>
    [HttpGet("myplaylist/{playlistId}/delete")]
    public IActionResult DeletePlaylist(string playlistId)
    {
        UpdateConfiguration(config => config.SavedPlaylists.RemoveAll(p => p.Id == playlistId));
        return SavedPlaylists();
    }

    /// <summary>
    /// GET /msx/youtube/myplaylist/{playlistId}/addvideo?video=VIDEO_ID
    /// Used by the "Save to ..." entries of the video panel; answers with a small confirmation panel.
    /// </summary>
    [HttpGet("myplaylist/{playlistId}/addvideo")]
    public Task<IActionResult> AddVideoFromPanel(
        string playlistId,
        [FromQuery] string video,
        CancellationToken cancellationToken) =>
        RunSafelyAsync(
            async () =>
            {
                var result = await AddVideosToPlaylistAsync(playlistId, null, new[] { video }, cancellationToken);
                if (result is null)
                {
                    return ErrorPage("That playlist no longer exists.", asPanel: true);
                }

                var message = result.AddedCount > 0
                    ? $"Saved to {result.PlaylistName}"
                    : $"Already in {result.PlaylistName}";

                return MsxPanel("Playlist", new List<object> { new { icon = "check", label = message, action = "back" } });
            },
            asPanel: true);

    // ---------------------------------------------------------------------
    // JSON endpoints for the in-Jellyfin browser (multi-select "add to playlist")
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/web/playlists - the saved playlists as plain JSON.</summary>
    [HttpGet("web/playlists")]
    public IActionResult WebPlaylists() => Ok(GetSavedPlaylistsSnapshot()
        .Select(playlist => new
        {
            id = playlist.Id,
            name = playlist.Name,
            videoCount = playlist.Videos.Count,
            thumbnailUrl = playlist.Videos.FirstOrDefault()?.ThumbnailUrl ?? string.Empty
        })
        .ToList());

    // ---------------------------------------------------------------------
    // "Play all": play a list of videos one after the other
    // ---------------------------------------------------------------------

    /// <summary>The MSX action that plays one YouTube video through the configured player page.</summary>
    private static string BuildPlayAction(string videoId) =>
        $"video:plugin:{Config.PlayerPluginUrl}?id={Uri.EscapeDataString(videoId)}";

    private static string PlaySessionCacheKey(string sessionId) => $"msx-youtube:play:{sessionId}";

    private string BuildPlaySessionUrl(string sessionId, int index) =>
        $"{ServerBaseUrl}/msx/youtube/play/{sessionId}/{index}";

    /// <summary>
    /// GET /msx/youtube/web/playsession?videos=ID1,ID2,...
    /// Stores the list under a new random session ID and returns the address of the first page.
    /// Media Station X fetches those pages itself and cannot send a Jellyfin login, so the random,
    /// hard-to-guess session ID is what authorises them (see PlaySessionPage).
    /// </summary>
    [HttpGet("web/playsession")]
    public IActionResult CreatePlaySession([FromQuery] string? videos)
    {
        var videoIds = (videos ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(YouTubeApiClient.ExtractVideoId)
            .OfType<string>()
            .Distinct()
            .Take(MaxPlaySessionVideos)
            .ToList();

        if (videoIds.Count == 0)
        {
            return BadRequest(new { error = "No valid video IDs were given." });
        }

        // 128 random bits: not guessable, and the list holds nothing but public YouTube video IDs.
        var sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _memoryCache.Set(PlaySessionCacheKey(sessionId), videoIds, PlaySessionLifetime);

        return Ok(new
        {
            sessionId,
            videoCount = videoIds.Count,
            firstUrl = BuildPlaySessionUrl(sessionId, 0)
        });
    }

    /// <summary>
    /// GET /msx/youtube/play/{sessionId}/{index} - an MSX "pages" definition for one video of a session.
    /// The page auto-plays its video; its big full-screen item loads the next page when selected, which is
    /// what the Next button does. The last video has no such action.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("play/{sessionId}/{index:int}")]
    public IActionResult PlaySessionPage(string sessionId, int index)
    {
        if (!_memoryCache.TryGetValue(PlaySessionCacheKey(sessionId), out List<string>? videoIds) ||
            videoIds is null ||
            index < 0 ||
            index >= videoIds.Count)
        {
            return NotFound();
        }

        var fullScreenItem = new Dictionary<string, object>
        {
            ["layout"] = "0,0,12,6",
            ["type"] = "default"
        };

        if (index + 1 < videoIds.Count)
        {
            fullScreenItem["action"] = $"content:{BuildPlaySessionUrl(sessionId, index + 1)}";
        }

        return Ok(new
        {
            type = "pages",
            pages = new[]
            {
                new
                {
                    action = BuildPlayAction(videoIds[index]),
                    items = new[] { fullScreenItem }
                }
            }
        });
    }

    /// <summary>GET /msx/youtube/web/channels - the saved channel libraries as plain JSON.</summary>
    [HttpGet("web/channels")]
    public IActionResult WebChannels()
    {
        List<SavedYouTubeChannel> channels;
        lock (ConfigurationLock)
        {
            channels = Config.SavedChannels.ToList();
        }

        return Ok(channels.Select(channel => new
        {
            channelId = channel.ChannelId,
            name = channel.DisplayName,
            thumbnailUrl = channel.ThumbnailUrl
        }));
    }

    // ---------------------------------------------------------------------
    // Standalone web UI (open /msx/youtube/webui, e.g. in an iframe)
    // ---------------------------------------------------------------------

    /// <summary>GET /msx/youtube/webui - the "Youtube Plugin" page with channel and playlist cards.</summary>
    [AllowAnonymous]
    [HttpGet("webui")]
    public IActionResult WebUiPage() => ServeEmbeddedFile("Web.webui.html", "text/html; charset=utf-8");

    /// <summary>GET /msx/youtube/webui.js - the script of that page.</summary>
    [AllowAnonymous]
    [HttpGet("webui.js")]
    public IActionResult WebUiScript() => ServeEmbeddedFile("Web.webui.js", "text/javascript; charset=utf-8");

    private IActionResult ServeEmbeddedFile(string relativeResourceName, string contentType)
    {
        var assembly = typeof(Plugin).Assembly;
        var resourceStream = assembly.GetManifestResourceStream($"{typeof(Plugin).Namespace}.{relativeResourceName}");
        return resourceStream is null ? NotFound() : File(resourceStream, contentType);
    }

    /// <summary>
    /// GET /msx/youtube/web/add?videos=ID1,ID2&amp;playlistId=... (or &amp;newPlaylistName=...)
    /// Adds several videos to an existing playlist, or to a new one created on the spot.
    /// </summary>
    [HttpGet("web/add")]
    public async Task<IActionResult> WebAddVideos(
        [FromQuery] string? videos,
        [FromQuery] string? playlistId,
        [FromQuery] string? newPlaylistName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(playlistId) && string.IsNullOrWhiteSpace(newPlaylistName))
        {
            return BadRequest(new { error = "Choose a playlist, or give a name for a new one." });
        }

        var videoIds = (videos ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        try
        {
            var result = await AddVideosToPlaylistAsync(playlistId, newPlaylistName, videoIds, cancellationToken);
            if (result is null)
            {
                return NotFound(new { error = "That playlist no longer exists." });
            }

            return Ok(new { playlistId = result.PlaylistId, playlistName = result.PlaylistName, addedCount = result.AddedCount });
        }
        catch (InvalidOperationException problem)
        {
            return BadRequest(new { error = problem.Message });
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "YouTube request failed. Check the API key and daily quota." });
        }
    }

    private sealed record AddToPlaylistResult(string PlaylistId, string PlaylistName, int AddedCount);

    /// <summary>
    /// Adds videos (up to 50) to an existing playlist, or to a newly created one when no playlist ID is given.
    /// Titles, thumbnails and channels come from a single YouTube lookup. Returns null if the playlist is gone.
    /// </summary>
    private async Task<AddToPlaylistResult?> AddVideosToPlaylistAsync(
        string? playlistId,
        string? newPlaylistName,
        IEnumerable<string> videoIdsOrLinks,
        CancellationToken cancellationToken)
    {
        var videoIds = videoIdsOrLinks
            .Select(YouTubeApiClient.ExtractVideoId)
            .OfType<string>()
            .Distinct()
            .Take(50)
            .ToList();

        if (videoIds.Count == 0)
        {
            throw new InvalidOperationException("No valid video IDs were given.");
        }

        // Check the target first so we do not spend quota on a playlist that no longer exists.
        var addToExisting = !string.IsNullOrWhiteSpace(playlistId);
        if (addToExisting && GetSavedPlaylistsSnapshot().All(playlist => playlist.Id != playlistId))
        {
            return null;
        }

        var lookup = await _youTube.GetVideosAsync(videoIds, cancellationToken);

        AddToPlaylistResult? result = null;
        UpdateConfiguration(config =>
        {
            SavedYouTubePlaylist? playlist;
            if (addToExisting)
            {
                playlist = config.SavedPlaylists.FirstOrDefault(p => p.Id == playlistId);
            }
            else
            {
                playlist = new SavedYouTubePlaylist
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = newPlaylistName!.Trim()
                };
                config.SavedPlaylists.Add(playlist);
            }

            if (playlist is null)
            {
                return;
            }

            var addedCount = 0;
            foreach (var video in lookup.Items)
            {
                if (playlist.Videos.Any(existing => existing.VideoId == video.Id))
                {
                    continue;
                }

                playlist.Videos.Add(new SavedYouTubeVideo
                {
                    VideoId = video.Id,
                    Title = video.Title,
                    ThumbnailUrl = video.ThumbnailUrl,
                    ChannelId = video.ChannelId,
                    ChannelTitle = video.Subtitle
                });
                addedCount++;
            }

            result = new AddToPlaylistResult(playlist.Id, playlist.Name, addedCount);
        });

        return result;
    }

    /// <summary>A copy of the saved playlists, safe to loop over while other requests change them.</summary>
    private static List<SavedYouTubePlaylist> GetSavedPlaylistsSnapshot()
    {
        lock (ConfigurationLock)
        {
            return Config.SavedPlaylists.ToList();
        }
    }

    private IActionResult SavedPlaylistPage(string playlistId, bool manageMode, VideoTitleFilter filter)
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
            // In manage mode, selecting a video removes it from the playlist (filters are not applied).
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
        tiles.AddRange(BuildFilterTiles($"myplaylist/{playlistId}", filter));

        var visibleVideos = videos.Where(video => filter.Matches(video.Title)).ToList();
        tiles.AddRange(visibleVideos.Select(video =>
            VideoTile(new YouTubeListItem(video.VideoId, video.Title, video.ThumbnailUrl, video.ChannelTitle, video.ChannelId))));

        if (visibleVideos.Count == 0 && filter.IsActive)
        {
            tiles.Add(MenuTile("No videos match the filters (select to clear)", "info", ContentAction($"myplaylist/{playlistId}")));
        }

        return MsxPage(FilteredHeadline(playlist.Name, filter), tiles);
    }

    // ---------------------------------------------------------------------
    // Keyword filters
    // ---------------------------------------------------------------------

    /// <summary>
    /// The tiles that let the user narrow a video list by title keywords. Each "add" tile opens the
    /// keyboard, then reloads the same page with the new keyword merged into the existing lists.
    /// </summary>
    /// <param name="path">The route of the list page (e.g. "channel/UC123").</param>
    /// <param name="filter">The filter currently applied.</param>
    /// <param name="listParameters">The page's own parameters (name, thumb, type, q...) to preserve.</param>
    private List<object> BuildFilterTiles(
        string path,
        VideoTitleFilter filter,
        params (string Name, string? Value)[] listParameters)
    {
        var parametersWithFilter = listParameters.Concat(filter.ToQueryParameters()).ToArray();

        var tiles = new List<object>
        {
            MenuTile("Only titles containing...", "filter-list", BuildInputAction(path, "addinc", "Only show titles containing", parametersWithFilter)),
            MenuTile("Hide titles containing...", "block", BuildInputAction(path, "addexc", "Hide titles containing", parametersWithFilter))
        };

        if (filter.IsActive)
        {
            tiles.Add(MenuTile($"Clear filters ({filter.Describe()})", "clear", ContentAction(path, listParameters)));
        }

        return tiles;
    }

    private static string FilteredHeadline(string headline, VideoTitleFilter filter) =>
        filter.IsActive ? $"{headline} (filtered)" : headline;

    /// <summary>
    /// Fetches a page and applies the filter. YouTube returns pages before we can filter them, so
    /// while a filter is active we keep reading further pages (up to a limit) until one result page is full.
    /// The returned token always continues exactly where scanning stopped, so no videos are skipped.
    /// </summary>
    private static async Task<YouTubePage> GetFilteredPageAsync(
        Func<string?, Task<YouTubePage>> fetchPage,
        VideoTitleFilter filter,
        string? pageToken,
        int maxPagesToScan)
    {
        if (!filter.IsActive)
        {
            return await fetchPage(pageToken);
        }

        var wantedItemCount = Math.Clamp(Config.ResultsPerPage, 1, 50);
        var matchingItems = new List<YouTubeListItem>();
        var nextToken = pageToken;
        var pagesScanned = 0;

        do
        {
            var page = await fetchPage(nextToken);
            pagesScanned++;
            matchingItems.AddRange(page.Items.Where(item => filter.Matches(item.Title)));
            nextToken = page.NextPageToken;
        }
        while (nextToken is not null && matchingItems.Count < wantedItemCount && pagesScanned < maxPagesToScan);

        return new YouTubePage(matchingItems, nextToken);
    }

    // ---------------------------------------------------------------------
    // Shared page building
    // ---------------------------------------------------------------------

    /// <summary>Builds a page of video tiles from a YouTube playlist, with filter tiles and a "Next page" tile.</summary>
    private async Task<IActionResult> VideoListPageAsync(
        string headline,
        string playlistId,
        string path,
        (string Name, string? Value)[] listParameters,
        VideoTitleFilter filter,
        string? pageToken,
        List<object> leadingTiles,
        CancellationToken cancellationToken,
        string? defaultChannelId = null)
    {
        var page = await GetFilteredPageAsync(
            token => _youTube.GetPlaylistVideosAsync(playlistId, token, cancellationToken),
            filter,
            pageToken,
            MaxPagesScannedWhenFiltering);

        var tiles = new List<object>(leadingTiles);
        if (string.IsNullOrEmpty(pageToken))
        {
            tiles.AddRange(BuildFilterTiles(path, filter, listParameters));
        }

        // If YouTube did not say who uploaded a video, assume the channel we are browsing.
        tiles.AddRange(page.Items.Select(video =>
            VideoTile(string.IsNullOrEmpty(video.ChannelId) && defaultChannelId is not null
                ? video with { ChannelId = defaultChannelId }
                : video)));

        if (page.Items.Count == 0 && filter.IsActive)
        {
            tiles.Add(MenuTile("No videos match the filters (select to clear)", "info", ContentAction(path, listParameters)));
        }

        if (!string.IsNullOrEmpty(page.NextPageToken))
        {
            // Carry the filter into the next page so it stays applied while paging.
            var nextPageParameters = listParameters
                .Concat(filter.ToQueryParameters())
                .Append(("pageToken", page.NextPageToken))
                .ToArray();
            tiles.Add(NextPageTile(BuildUrl(path, nextPageParameters)));
        }

        return MsxPage(FilteredHeadline(headline, filter), tiles);
    }

    /// <summary>
    /// A tile that plays a video through MSX's YouTube iframe player plugin. It also carries an
    /// "info" button (shown while watching) that opens a panel with options for this video.
    /// </summary>
    private object VideoTile(YouTubeListItem video) => new
    {
        title = video.Title,
        titleFooter = video.Subtitle,
        image = video.ThumbnailUrl,
        playerLabel = video.Title,
        action = BuildPlayAction(video.Id),
        properties = new Dictionary<string, string>
        {
            ["button:content:icon"] = "info",
            ["button:content:action"] = BuildVideoPanelAction(video)
        }
    };

    /// <summary>
    /// Builds the "panel:json:..." action for a video: a side panel offering "open the channel" and
    /// "save to playlist X" for every saved playlist. The panel is embedded in the action as base64 JSON.
    /// </summary>
    private string BuildVideoPanelAction(YouTubeListItem video)
    {
        var panelItems = new List<object>();

        // Only offer the channel when we know it (videos saved earlier may not have it recorded).
        if (!string.IsNullOrEmpty(video.ChannelId))
        {
            var channelLabel = string.IsNullOrEmpty(video.Subtitle) ? "Open channel" : $"Open channel: {video.Subtitle}";
            panelItems.Add(new
            {
                icon = "subscriptions",
                label = channelLabel,
                action = ContentAction($"channel/{video.ChannelId}", ("name", video.Subtitle))
            });
        }

        // One "save" entry per playlist; each loads a small confirmation panel from our server.
        foreach (var playlist in GetSavedPlaylistsSnapshot())
        {
            panelItems.Add(new
            {
                icon = "playlist-add",
                label = $"Save to {playlist.Name}",
                action = $"panel:{BuildUrl($"myplaylist/{playlist.Id}/addvideo", ("video", video.Id))}"
            });
        }

        if (GetSavedPlaylistsSnapshot().Count == 0)
        {
            panelItems.Add(new { icon = "info", label = "No playlists yet - create one under My playlists", action = "back" });
        }

        var panel = new
        {
            type = "list",
            headline = video.Title,
            template = new { type = "control", layout = "0,0,6,1", color = "msx-glass" },
            items = panelItems
        };

        var panelJson = JsonSerializer.Serialize(panel);
        return "panel:json:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(panelJson));
    }

    /// <summary>Wraps items in MSX Formatted JSON for a side panel.</summary>
    private IActionResult MsxPanel(string headline, List<object> items) => Ok(new
    {
        type = "list",
        headline,
        template = new { type = "control", layout = "0,0,6,1", color = "msx-glass" },
        items
    });

    private static object MenuTile(string title, string icon, string action) => new { title, icon, action };

    private static object NextPageTile(string nextPageUrl) =>
        MenuTile("Next page", "navigate-next", $"content:{nextPageUrl}");

    /// <summary>Wraps tiles in MSX Formatted JSON for a content page.</summary>
    private IActionResult MsxPage(string headline, List<object> items) => Ok(new
    {
        type = "list",

        // Not an MSX property: read only by the in-Jellyfin browser page, which wraps videos
        // in an MSX iframe (embedding YouTube directly gives error 153).
        msxWebAppUrl = Config.MsxWebAppUrl,
        headline,
        template = new { type = "separate", layout = "0,0,4,3", color = "msx-glass" },
        items
    });

    private static object MenuItem(string label, string icon, string data) => new { label, icon, data };
    private static object MenuSeparator(string label, string icon, string type) => new { label, icon, type };

    private IActionResult MsxMenu(string headline, List<object> menu) => Ok(new
    {
        type = "list",

        // Not an MSX property: read only by the in-Jellyfin browser page, which wraps videos
        // in an MSX iframe (embedding YouTube directly gives error 153).
	logo = "https://notflix.pknw1.co.uk/web/logo-wide.png",
        headline,
        menu
    });

    /// <summary>
    /// Shows a message as a single tile that returns to the start page,
    /// or, when requested from a panel, as a one-line panel that closes itself.
    /// </summary>
    private IActionResult ErrorPage(string message, bool asPanel = false) => asPanel
        ? MsxPanel("YouTube", new List<object> { new { icon = "info", label = message, action = "back" } })
        : MsxPage("YouTube", new List<object>
        {
            MenuTile(message, "info", ContentAction("start"))
        });

    /// <summary>Runs a handler and turns expected failures into a readable page instead of an HTTP error.</summary>
    private async Task<IActionResult> RunSafelyAsync(Func<Task<IActionResult>> handler, bool asPanel = false)
    {
        try
        {
            return await handler();
        }
        catch (InvalidOperationException problem)
        {
            return ErrorPage(problem.Message, asPanel);
        }
        catch (HttpRequestException youTubeError)
        {
            return ErrorPage($"YouTube request failed ({(int?)youTubeError.StatusCode}). Check the API key and daily quota.", asPanel);
        }
    }

    // ---------------------------------------------------------------------
    // URL and action helpers
    // ---------------------------------------------------------------------

    private string ServerBaseUrl => $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

    /// <summary>Builds an absolute URL to one of our endpoints, adding the access key only if this request used it.</summary>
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

        if (_linksNeedAccessKey)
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

