# MSX YouTube (Jellyfin 10.11 plugin)

Serves YouTube to Media Station X (MSX) as Formatted JSON: search (videos, channels, playlists),
saved "Channel" libraries, saved playlists of video links, and playback through MSX's own
YouTube iframe player plugin.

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
- **Access key**: generated on first run. Every MSX address needs `?key=...`.
- The page shows your **MSX start address**, e.g. `https://notflix.pknw1.co.uk/msx/youtube/start?key=...`

Open it in MSX with the content address (for example
`http://msx.benzac.de/?start=content:<start address>` while testing),
or add it as an item in your own MSX menu.

## Endpoints (all GET, all take `?key=`)

| Path | Purpose |
|---|---|
| `/msx/youtube/start` | Home page |
| `/msx/youtube/search?type=video\|channel\|playlist&q=` | Search results |
| `/msx/youtube/channel/{id}` | Channel uploads (+ save / remove tile) |
| `/msx/youtube/channels` | Saved channel libraries |
| `/msx/youtube/ytplaylist/{id}` | A public YouTube playlist |
| `/msx/youtube/playlists` | Saved playlists (+ create) |
| `/msx/youtube/myplaylist/{id}` | A saved playlist (+ add link, edit) |

## Notes

- Searches cost 100 quota units (about 100 per day on the default quota). Responses are cached.
- Saved channels and playlists are stored in the plugin's XML configuration file.
- Some videos disallow embedding and will not play.
- Playback uses `video:plugin:http://msx.benzac.de/plugins/youtube.html?id=...`.
  Change the player page URL in settings if you host your own copy.
