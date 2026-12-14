# MSX YouTube (Jellyfin 10.11 plugin)

Serves YouTube to Media Station X (MSX) as Formatted JSON: search (videos, channels, playlists),
saved "Channel" libraries, saved playlists of video links, and playback through MSX's own
YouTube iframe player plugin. The same pages are also available inside the Jellyfin web UI.
Every Jellyfin user has their own API key, channels and playlists.

> Status: written but **not yet compiled or tested**. Expect to fix a few compile errors on the first build.

## Build

1. Install the .NET 9 SDK.
2. From this folder: `dotnet publish -c Release -o out`
   (if NuGet cannot find `Jellyfin.Controller 10.11.0`, use the newest 10.11.x in the `.csproj`).

## Install

1. Create a folder named `MsxYouTube_1.0.0.0` inside Jellyfin's `plugins` directory.
2. Copy `out/Jellyfin.Plugin.MsxYouTube.dll` and `meta.json` into it (only these two files).
3. Restart Jellyfin.

## How users and data work

- **Per user, in their own file:** `<Jellyfin config>/plugins/configurations/Jellyfin.Plugin.MsxYouTube/users/<userId>.json`
  holds that user's settings (YouTube API key, access key, player page, results per
  page), saved channels and saved playlists with their videos. Users never see each other's data.
  The file is created with defaults the first time a user opens the plugin.
- **Server-wide (administrator):** Dashboard > Plugins > MSX YouTube: an optional shared API key,
  cache minutes, the side-menu entry, and the defaults copied into new users.
- **Identifying the user:** the Jellyfin pages use the signed-in user. Media Station X cannot send a login,
  so each user has an **access key** and uses addresses like `<server>/msx/youtube/start?key=<their key>`.
  The key tells the plugin whose data to use, so treat it like a password. Every request must carry a
  valid key or a Jellyfin login; there is no longer an "open" mode.
- **Each user's settings:** open the YouTube page and expand "My settings". There they set their API key
  (never shown again in full, and only changeable while signed in to Jellyfin, not with an access key),
  see their MSX addresses, and can generate a new access key.
- **YouTube quota:** a user's own key uses their own quota. People without a key use the administrator's
  shared key, if one is set, and then share its quota. Searches cost 100 units; the default is 10,000 a day.

## Upgrading from the single-user version

The old API key, access key, channels and playlists stay in the plugin's settings file until an
administrator hands them to a user: Dashboard > Plugins > MSX YouTube > "Data from the single-user
version" > choose the user > "Move it to this user". The old access key goes with it, so MSX addresses
you already set up keep working. Until you do this, those old addresses will not work.

## Using it

**In MSX:** open your start address as a content address (for example
`https://msx.benzac.de/?start=content:<your start address>` while testing), or add it to your MSX menu.

**In Jellyfin:** open `#/configurationpage?name=MsxYouTubeBrowser`, or enable the side-menu entry.

**Video options panel:** every video tile carries an "info" button (MSX shows it while watching; the
Jellyfin page shows it on the tile and as "Options" in the player) with "open the channel" and "save to
<playlist>" for your playlists.

**Selecting several videos (Jellyfin page):** "Select videos", tick videos (the selection survives paging),
then "Add to playlist..." to pick a playlist or create one.

**Playback in Jellyfin:** the Jellyfin pages (the YouTube page and the standalone page) play videos in a
direct YouTube embed. The player iframe must carry `referrerpolicy="strict-origin-when-cross-origin"`;
without a referrer YouTube answers with error 153. (Media Station X itself still plays through its own
YouTube player page.)

**Play all:** pages with videos show "Play all", which gives the videos on the page to YouTube's player as one
playlist (`embed/<first>?playlist=<the rest>`), so it moves from one to the next by itself and its own
controls skip. It plays the videos currently on the page, so keyword filters and "results per page" apply.
While it runs, the Previous/Next/Options buttons are hidden, because this page cannot tell which video is showing.

**Standalone page:** `/msx/youtube/webui` is a simpler "Youtube Plugin" page with "My Channels" and
"My Playlists" card rows. It is meant for an iframe (for example Custom Tabs). Put your own key in its
address (`/msx/youtube/webui?key=<your access key>`) or open it on your Jellyfin address while signed in.
Do not add a trailing slash.

**Keyword filters:** on lists of videos, "Only titles containing..." keeps titles with at least one of the
include keywords; "Hide titles containing..." removes titles with any exclude keyword. Matching ignores
case; separate keywords with commas. Filters stay applied while paging and are not saved with a channel.

## Endpoints

All need `?key=<access key>` or a Jellyfin login, except the two marked "open".

| Path | Purpose |
|---|---|
| `/msx/youtube/start` | Home page |
| `/msx/youtube/search?type=video\|channel\|playlist&q=` | Search results |
| `/msx/youtube/channel/{id}` | Channel uploads |
| `/msx/youtube/channels`, `/playlists`, `/ytplaylist/{id}`, `/myplaylist/{id}` | Saved channels, playlists, public playlists |
| `/msx/youtube/myplaylist/{id}/addvideo?video=` | Save one video (answers with a panel) |
| `/msx/youtube/web/playlists`, `/web/channels` | Cards for the standalone page |
| `/msx/youtube/web/add` | Add several videos to a playlist |
| `/msx/youtube/web/settings` (GET, POST), `/web/settings/access-key` (POST) | My settings (Jellyfin login only) |
| `/msx/youtube/web/admin/adopt-legacy` (POST) | One-time migration (administrators) |
| `/msx/youtube/webui`, `/webui.js` | The standalone page (open) |
| `/msx/youtube/web/playsession`, `/play/{session}/{index}` | MSX "pages" play sessions. Not used by the Jellyfin pages any more; kept for MSX use |

## Notes

- Saved channels and playlists live in the user's file, written after every change.
- Files of deleted Jellyfin users are left in place; delete them by hand if you like.
- Some videos disallow embedding and will not play.
- Playback in MSX uses `video:plugin:<player page>?id=...` (default `https://msx.benzac.de/plugins/youtube.html`).
