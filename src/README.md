# MSX YouTube (Jellyfin 10.11 plugin)

Serves YouTube to Media Station X (MSX) as Formatted JSON: search (videos, channels, playlists),
saved "Channel" libraries, saved playlists of video links, and playback through MSX's own
YouTube iframe player plugin. The same pages are also available inside the Jellyfin web UI.

> Status: written but **not yet compiled or tested**. Expect to fix a few compile errors on the first build.

## Build

1. Install the .NET 9 SDK.
2. From this folder:

   ```
   dotnet publish -c Release -o out
   ```

   If NuGet cannot find `Jellyfin.Controller 10.11.0`, change the version in the `.csproj`
   to the newest 10.11.x that exists.

## Install

1. Create a folder named `MsxYouTube_1.0.0.0` inside Jellyfin's `plugins` directory.
2. Copy `out/Jellyfin.Plugin.MsxYouTube.dll` and `meta.json` into it
   (only these two files, not the Jellyfin DLLs).
3. Restart Jellyfin.

## Configure

Dashboard > Plugins > MSX YouTube:

- **YouTube Data API v3 key**: create one in Google Cloud Console.
- **Access key**: generated on first run. MSX addresses need `?key=...`.
- **Side menu entry** (optional): adds "YouTube (MSX)" to Jellyfin's side menu.
- The page shows your **MSX start address**, e.g. `https://notflix.pknw1.co.uk/msx/youtube/start?key=...`

## Using it

**In MSX:** open the start address as a content address (for example
`https://msx.benzac.de/?start=content:<start address>` while testing), or add it to your own MSX menu.

**In Jellyfin:** open `#/configurationpage?name=MsxYouTubeBrowser` (there is a link on the settings
page), or tick the side-menu option. Logged-in Jellyfin users need no access key there.

**Video options panel:** every video tile carries an "info" button (MSX shows it while watching,
the Jellyfin browser shows it on the tile and as "Options" in the player). It opens a panel to open the
video's channel or save the video to any saved playlist. Videos saved before channels were recorded
have no "Open channel" entry until they are added again.

**Play all:** channel, playlist and search pages with videos show a "Play all" button (in both
Jellyfin pages). It plays the videos currently on the page, one after another, using the page's keyword
filters and "results per page" setting (raise that, up to 50, to queue more). The list is held by the
plugin under a random session ID for 12 hours; each video is served as its own MSX "pages" definition
(`/msx/youtube/play/{session}/{index}`) whose full-screen item loads the next video when selected.
While "Play all" runs, the Previous/Next/Options buttons of the Jellyfin player are hidden, because the
MSX page moves on by itself and the Jellyfin page cannot tell which video is showing.

**Standalone page:** `/msx/youtube/webui` is a separate, simpler page titled "Youtube Plugin": a
"My Channels" row (buttons: search channels, search videos) and a "My Playlists" row (buttons: search
playlists, add playlist), one card per channel or playlist. Selecting a card opens it in the same page,
and videos play and show the same options panel. It has no settings. It is meant to be shown in an
iframe (for example with the Custom Tabs plugin) but also works on its own. It authorises itself with
`?key=<access key>` in its address or, on the Jellyfin address, with the logged-in user's session.
Do not add a trailing slash to the address.

**Selecting several videos (Jellyfin browser):** press "Select videos", tick videos (the selection
survives paging), then "Add to playlist..." to pick a playlist or create a new one.

**Settings in the browser page:** administrators get an expandable "Settings" section at the bottom
of the browser page with every option, plus a link to the full settings page.

**Keyword filters:** on any list of videos (channel uploads, public playlists, saved playlists,
video search results) the first page has two tiles:

- "Only titles containing..." keeps videos whose title contains at least one of the include keywords.
- "Hide titles containing..." removes videos whose title contains any of the exclude keywords.

Each use adds to the list (separate several keywords with commas). "Clear filters" resets them.
Filters stay applied while paging and are not saved with a channel yet.
Matching ignores upper/lower case. While filtering, up to 5 YouTube pages are scanned to fill
one page of results (1 quota unit each for channels/playlists; video search scans one page only).

## Endpoints (all GET)

| Path | Purpose |
|---|---|
| `/msx/youtube/start` | Home page |
| `/msx/youtube/search?type=video\|channel\|playlist&q=` | Search results |
| `/msx/youtube/channel/{id}` | Channel uploads (+ save / remove tile) |
| `/msx/youtube/channels` | Saved channel libraries |
| `/msx/youtube/ytplaylist/{id}` | A public YouTube playlist |
| `/msx/youtube/playlists` | Saved playlists (+ create) |
| `/msx/youtube/myplaylist/{id}` | A saved playlist (+ add link, edit) |
| `/msx/youtube/myplaylist/{id}/addvideo?video=` | Save one video (answers with a panel) |
| `/msx/youtube/webui` | The standalone "Youtube Plugin" page |
| `/msx/youtube/web/playlists`, `/msx/youtube/web/channels` | Playlists / channels as JSON (cards) |
| `/msx/youtube/web/add?videos=a,b&playlistId=` or `&newPlaylistName=` | Add several videos |

List pages also accept `inc=` and `exc=` (comma-separated keywords). Access is granted by a
valid `?key=` or by a logged-in Jellyfin user.

## Notes

- Searches cost 100 quota units (about 100 per day on the default quota). Responses are cached.
- Saved channels and playlists are stored in the plugin's XML configuration file.
- Any logged-in Jellyfin user can use the in-app browser, and so can spend your YouTube quota.
- Some videos disallow embedding and will not play.
- In the Jellyfin browser, videos play inside an iframe of the MSX web app (setting: "MSX web app
  address"), because embedding YouTube directly from a Jellyfin page fails with error 153. The
  player page (setting: "MSX YouTube player page") must be one MSX can load.
- To run the endpoints without any access check, clear the Access key in settings. The code
  should not need editing for that.
- Playback in MSX uses `video:plugin:https://msx.benzac.de/plugins/youtube.html?id=...`.
  Change the player page URL in settings if you host your own copy.
