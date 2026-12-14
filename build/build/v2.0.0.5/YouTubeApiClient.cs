using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.Extensions.Caching.Memory;

namespace Jellyfin.Plugin.MsxYouTube;

/// <summary>What kind of thing a YouTube search should return.</summary>
public enum YouTubeSearchType
{
    Video,
    Channel,
    Playlist
}

/// <summary>One search result or playlist entry, reduced to what MSX tiles need.</summary>
public record YouTubeListItem(string Id, string Title, string ThumbnailUrl, string Subtitle, string ChannelId = "");

/// <summary>One page of results plus the token for the next page (null on the last page).</summary>
public record YouTubePage(List<YouTubeListItem> Items, string? NextPageToken);

/// <summary>The YouTube API key and page size to use for one request (they differ per user).</summary>
public record YouTubeAccess(string ApiKey, int ResultsPerPage);

/// <summary>
/// Thin wrapper around the YouTube Data API v3. Responses are cached because
/// the default quota is only 10,000 units per day (a search costs 100 units).
/// </summary>
public class YouTubeApiClient
{
    private const string ApiBaseUrl = "https://www.googleapis.com/youtube/v3";

    // A YouTube video ID is always 11 characters of letters, digits, "-" and "_".
    private static readonly Regex VideoIdPattern = new("^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;

    public YouTubeApiClient(IHttpClientFactory httpClientFactory, IMemoryCache cache)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
    }

    /// <summary>Searches YouTube for videos, channels or playlists (100 quota units).</summary>
    public Task<YouTubePage> SearchAsync(
        YouTubeAccess access,
        YouTubeSearchType searchType,
        string query,
        string? pageToken,
        CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, string>
        {
            ["part"] = "snippet",
            ["type"] = searchType.ToString().ToLowerInvariant(),
            ["q"] = query,
            ["maxResults"] = ClampResultsPerPage(access.ResultsPerPage).ToString()
        };
        AddPageToken(parameters, pageToken);

        return GetCachedPageAsync(access, "search", parameters, ParseSearchResults, cancellationToken);
    }

    /// <summary>
    /// Lists the videos of a playlist (1 quota unit). A channel's uploads are
    /// simply a playlist, so this serves both channels and playlists.
    /// </summary>
    public Task<YouTubePage> GetPlaylistVideosAsync(
        YouTubeAccess access,
        string playlistId,
        string? pageToken,
        CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, string>
        {
            ["part"] = "snippet",
            ["playlistId"] = playlistId,
            ["maxResults"] = ClampResultsPerPage(access.ResultsPerPage).ToString()
        };
        AddPageToken(parameters, pageToken);

        return GetCachedPageAsync(access, "playlistItems", parameters, ParsePlaylistItems, cancellationToken);
    }

    /// <summary>Looks up one video's title, thumbnail and channel (1 quota unit). Returns null if not found.</summary>
    public async Task<YouTubeListItem?> GetVideoAsync(YouTubeAccess access, string videoId, CancellationToken cancellationToken)
    {
        var page = await GetVideosAsync(access, new[] { videoId }, cancellationToken).ConfigureAwait(false);
        return page.Items.FirstOrDefault();
    }

    /// <summary>
    /// Looks up up to 50 videos in a single call (1 quota unit in total).
    /// Videos that are private or removed are simply missing from the result.
    /// </summary>
    public Task<YouTubePage> GetVideosAsync(YouTubeAccess access, IReadOnlyList<string> videoIds, CancellationToken cancellationToken)
    {
        // Note: the API does not allow "maxResults" together with an "id" filter.
        var parameters = new Dictionary<string, string>
        {
            ["part"] = "snippet",
            ["id"] = string.Join(",", videoIds.Take(50))
        };

        return GetCachedPageAsync(access, "videos", parameters, ParseVideos, cancellationToken);
    }

    /// <summary>
    /// Every channel has a hidden "uploads" playlist whose ID is the channel ID
    /// with the leading "UC" replaced by "UU". This avoids an extra API call.
    /// </summary>
    public static string UploadsPlaylistIdForChannel(string channelId)
    {
        if (!channelId.StartsWith("UC", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Channel IDs must start with 'UC'.");
        }

        return "UU" + channelId.Substring(2);
    }

    /// <summary>
    /// Accepts a full YouTube link (watch, youtu.be, shorts, embed, live) or a bare
    /// 11-character video ID and returns the video ID, or null if none is found.
    /// </summary>
    public static string? ExtractVideoId(string input)
    {
        input = input.Trim();
        if (VideoIdPattern.IsMatch(input))
        {
            return input;
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        var pathSegments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? candidate = null;

        if (host.EndsWith("youtu.be", StringComparison.Ordinal))
        {
            // https://youtu.be/VIDEO_ID
            candidate = pathSegments.FirstOrDefault();
        }
        else if (host.EndsWith("youtube.com", StringComparison.Ordinal) ||
                 host.EndsWith("youtube-nocookie.com", StringComparison.Ordinal))
        {
            // https://www.youtube.com/watch?v=VIDEO_ID
            candidate = HttpUtility.ParseQueryString(uri.Query)["v"];

            // https://www.youtube.com/shorts/VIDEO_ID  (also /embed/ and /live/)
            if (candidate is null && pathSegments.Length >= 2 &&
                pathSegments[0] is "shorts" or "embed" or "live")
            {
                candidate = pathSegments[1];
            }
        }

        return candidate is not null && VideoIdPattern.IsMatch(candidate) ? candidate : null;
    }

    // ---------------------------------------------------------------------
    // Request plumbing
    // ---------------------------------------------------------------------

    private static int ClampResultsPerPage(int resultsPerPage) => Math.Clamp(resultsPerPage, 1, 50);

    private static void AddPageToken(Dictionary<string, string> parameters, string? pageToken)
    {
        if (!string.IsNullOrEmpty(pageToken))
        {
            parameters["pageToken"] = pageToken;
        }
    }

    /// <summary>Returns a cached page if we have one, otherwise calls YouTube and caches the result.</summary>
    private async Task<YouTubePage> GetCachedPageAsync(
        YouTubeAccess access,
        string endpoint,
        Dictionary<string, string> parameters,
        Func<JsonElement, YouTubePage> parseResponse,
        CancellationToken cancellationToken)
    {
        var cacheKey = "msx-youtube:" + endpoint + "?" +
            string.Join("&", parameters.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));

        if (_cache.TryGetValue(cacheKey, out YouTubePage? cachedPage) && cachedPage is not null)
        {
            return cachedPage;
        }

        using var document = await SendApiRequestAsync(access, endpoint, parameters, cancellationToken).ConfigureAwait(false);
        var page = parseResponse(document.RootElement);

        var cacheMinutes = Plugin.Instance!.Configuration.CacheMinutes;
        if (cacheMinutes > 0)
        {
            _cache.Set(cacheKey, page, TimeSpan.FromMinutes(cacheMinutes));
        }

        return page;
    }

    private async Task<JsonDocument> SendApiRequestAsync(
        YouTubeAccess access,
        string endpoint,
        Dictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        var apiKey = access.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("No YouTube API key is set. Add yours under Settings on the YouTube page.");
        }

        var queryString = string.Join("&", parameters.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/{endpoint}?{queryString}");

        // Sending the key as a header keeps it out of URLs, and so out of any logs.
        request.Headers.Add("X-Goog-Api-Key", apiKey);

        using var httpClient = _httpClientFactory.CreateClient();
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Response parsing
    // ---------------------------------------------------------------------

    private static YouTubePage ParseSearchResults(JsonElement root)
    {
        var items = new List<YouTubeListItem>();
        foreach (var item in GetItems(root))
        {
            // The ID lives in a different field depending on what was searched for.
            var id = FirstNonEmpty(
                GetString(item, "id", "videoId"),
                GetString(item, "id", "channelId"),
                GetString(item, "id", "playlistId"));
            if (id.Length == 0)
            {
                continue;
            }

            items.Add(new YouTubeListItem(
                id,
                DecodeTitle(GetString(item, "snippet", "title")),
                PickThumbnail(item),
                DecodeTitle(GetString(item, "snippet", "channelTitle")),
                GetString(item, "snippet", "channelId")));
        }

        return new YouTubePage(items, EmptyToNull(GetString(root, "nextPageToken")));
    }

    private static YouTubePage ParsePlaylistItems(JsonElement root)
    {
        var items = new List<YouTubeListItem>();
        foreach (var item in GetItems(root))
        {
            var videoId = GetString(item, "snippet", "resourceId", "videoId");
            var title = DecodeTitle(GetString(item, "snippet", "title"));

            // Deleted and private videos still appear in playlists, so skip them.
            if (videoId.Length == 0 || title is "Deleted video" or "Private video")
            {
                continue;
            }

            items.Add(new YouTubeListItem(
                videoId,
                title,
                PickThumbnail(item),
                DecodeTitle(GetString(item, "snippet", "videoOwnerChannelTitle")),
                GetString(item, "snippet", "videoOwnerChannelId")));
        }

        return new YouTubePage(items, EmptyToNull(GetString(root, "nextPageToken")));
    }

    private static YouTubePage ParseVideos(JsonElement root)
    {
        var items = new List<YouTubeListItem>();
        foreach (var item in GetItems(root))
        {
            var videoId = GetString(item, "id");
            if (videoId.Length == 0)
            {
                continue;
            }

            items.Add(new YouTubeListItem(
                videoId,
                DecodeTitle(GetString(item, "snippet", "title")),
                PickThumbnail(item),
                DecodeTitle(GetString(item, "snippet", "channelTitle")),
                GetString(item, "snippet", "channelId")));
        }

        return new YouTubePage(items, null);
    }

    // ---------------------------------------------------------------------
    // Small JSON helpers
    // ---------------------------------------------------------------------

    private static IEnumerable<JsonElement> GetItems(JsonElement root) =>
        root.TryGetProperty("items", out var itemsElement) && itemsElement.ValueKind == JsonValueKind.Array
            ? itemsElement.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    /// <summary>Walks a property path and returns the string found there, or "" if anything is missing.</summary>
    private static string GetString(JsonElement element, params string[] propertyPath)
    {
        foreach (var propertyName in propertyPath)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var next))
            {
                return string.Empty;
            }

            element = next;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : string.Empty;
    }

    /// <summary>Picks the largest thumbnail that exists, since not every item has every size.</summary>
    private static string PickThumbnail(JsonElement item)
    {
        var url = FirstNonEmpty(
            GetString(item, "snippet", "thumbnails", "high", "url"),
            GetString(item, "snippet", "thumbnails", "medium", "url"),
            GetString(item, "snippet", "thumbnails", "default", "url"));

        // Some channel thumbnails come back protocol-relative ("//yt3.ggpht.com/...").
        return url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url;
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => value.Length > 0) ?? string.Empty;

    private static string? EmptyToNull(string value) => value.Length == 0 ? null : value;

    /// <summary>Search results contain HTML entities such as &amp;#39; that need decoding.</summary>
    private static string DecodeTitle(string title) => WebUtility.HtmlDecode(title);
}
