# scrap 2.0 for Mac

Everything added in scrap 2.0 (PR #14, merged into `main` as `d9b3206`, a follow-up PR, and the `artist-tabs` branch). The app, widget, [untitled] helper and Safari extension are versioned 2.0.

---

# In-app artist, album, track & tag pages

Clicking an artist, album, track or tag anywhere in scrap now opens an in-app page instead of jumping to last.fm. This is ported from the iPhone version (`~/scrapiOS/MUSIC_PAGES.md`) and adapted for the Mac.

## Where it applies

Every last.fm `/music/...` and `/tag/...` link is intercepted through SwiftUI's `openURL` environment:

- Now Playing (track, artist, album, tags, top tracks/albums, similar artists, "More about *artist*")
- Scrobbles
- Reports (including top tags)
- Profile charts and the "See more" chart gallery
- Links inside the pages themselves

User and friend profile links still open on last.fm.

## The window

The main window is fixed at 680×350, so the pages open in a separate resizable window (560×720 by default) instead of a bottom sheet.

- Clicking a link from the main app shows that page in the window and brings it to the front.
- Clicking a link inside the window opens the new page on top. A **Back** button (⌘[) appears at the top left.
- **Top right:** **Share** opens the macOS share menu for the page's last.fm link. Its first item is **Open in last.fm**, shown with the last.fm logo.
- Close the window with the normal close button.

## The page

- **Header:** the name in large bold text. For albums the artist is underneath; for tracks it's `Artist - Album`. Each part opens its own page.
- **Artwork:** large cover image (artist photo for artists, the tag's most popular artist for tags).
- **Stats:** three columns: **Listeners**, **Scrobbles** (across all of last.fm) and **Your scrobbles**. Tags show **Taggings** instead of Scrobbles.
- **Tags:** tag chips (**Similar tags** on tag pages, shown only when last.fm has some).
- **About:** description trimmed to 5 lines. **View more** opens the full text in a resizable sheet.
- **Your scrobbles:** a monthly bar chart (see below).

### Lists

Every list on artist and tag pages shows the first 5 entries, with a **View more** link that expands it to 10. Each section expands on its own.

### Artist pages

1. Popular tracks
2. Popular albums
3. Your top tracks by this artist
4. Your top albums by this artist
5. Similar artists, shown as a horizontal carousel

### Album pages

1. Full tracklist with track numbers and durations. Each track opens its own page.
2. "More by *artist*" carousel. last.fm's API has no similar-albums endpoint, so this replaces it.

### Track pages

1. Similar tracks carousel

### Tag pages

1. Popular artists
2. Popular albums
3. Popular tracks
4. Your top artists
5. Your top albums
6. Your top tracks

## "Your scrobbles" chart

Sits under the About section on every page.

- One bar per month for the last 12 months (current month on the right), labelled with the month's first letter.
- Bar height = how many times you scrobbled the artist, album or track that month. The busiest month is highlighted.
- The scale on the right always shows at most three values, starting at 0, rounded to fit your busiest month: a peak of 500 gives `0 / 250 / 500`, a peak of 2,000 gives `0 / 1,000 / 2,000`.
- Data comes from `user.getWeeklyArtistChart` / `user.getWeeklyAlbumChart` / `user.getWeeklyTrackChart`, called with each month's date range (4 requests at a time).
- Each month's chart is cached for the session and reused across pages. The current month refreshes after 10 minutes.

## How "your top" lists work

last.fm has no endpoint for these.

- **Artist pages:** scrap walks your all-time `user.getTopTracks` / `user.getTopAlbums` charts (500 per page, up to 6 pages) and filters by artist. It stops early once it has enough results or has accounted for all your plays of that artist. Pages are cached for 15 minutes.
- **Tag pages:** scrap takes the tag's top 500 artists (`tag.getTopArtists`).
  - **Your top artists:** your top 1,000 artists that are in that set.
  - **Your top albums and tracks:** entries from your top 1,000 of each that are by those artists.
  - **Your scrobbles** (stat and chart): your plays of those artists.

  An artist outside the tag's top 500 isn't counted, even if you tagged them yourself.

## last.fm API calls used

`artist.getInfo`, `album.getInfo`, `track.getInfo`, `tag.getInfo`, `artist.getTopTracks`, `artist.getTopAlbums`, `artist.getSimilar`, `track.getSimilar`, `tag.getSimilar`, `tag.getTopArtists`, `tag.getTopAlbums`, `tag.getTopTracks`, `user.getTopArtists`, `user.getTopTracks`, `user.getTopAlbums`, `user.getWeekly*Chart`.

---

# Profile updates

## Join date

Under the scrobble count on the Profile page: **Joined 28 Jul 2022** (from `user.getInfo` → `registered`).

## "last.fm and You"

A new row under the profile card:

| Item | Icon (SF Symbol) | Shows |
| --- | --- | --- |
| Artists | `music.mic` | How many **different** artists you've scrobbled |
| Albums | `square.stack` | How many different albums |
| Tracks | `music.note` | How many different tracks |

These are counts of distinct items, not scrobble totals. They come from `user.getInfo` (`artist_count` / `album_count` / `track_count`) when last.fm includes them; otherwise from the `total` of your all-time `user.getTopArtists` / `getTopAlbums` / `getTopTracks` charts.

## New chart periods

The period picker (Profile charts and "See more") now offers:

1. **Last 24 hours** *(new)*
2. Last 7 days
3. Last 30 days
4. **Last 6 months** *(new, last.fm's `6month` period)*
5. **2026** *(new; always the current year, counted from January 1st)*
6. Last 365 days
7. All time

last.fm's top charts have no 24-hour or calendar-year period, so those options use `user.getWeeklyArtistChart` / `getWeeklyAlbumChart` / `getWeeklyTrackChart` for exactly the last 24 hours, or from Jan 1 to now. Results are sorted by plays and cached for 5 minutes. Those charts don't include artwork, so album and track covers are looked up per row.

---

# Discord Rich Presence: an app ID per service

Before, every service used the one `DISCORD_APPLICATION_ID`, so Spotify and [untitled] also showed as "Listening to Apple Music".

- Two new optional `.env` keys: `DISCORD_APPLICATION_ID_SPOTIFY` and `DISCORD_APPLICATION_ID_UNTITLED`.
- Apple Music keeps using `DISCORD_APPLICATION_ID`. Spotify and [untitled] fall back to it when their own ID isn't set.
- Discord ties each connection to one app ID, so when you switch to a service with a different ID, scrap disconnects and reconnects under the new one. The old activity is cleared.
- The preview in the Discord settings shows "Listening to …" with the name of the Discord app the selected service uses.
- The README documents the new keys.

---

# Now Playing

## Local Apple Music covers

When the song is playing in Apple Music on this Mac, the cover in Now Playing and in the highlighted "Now playing" card in Scrobbles is read straight from the Music app instead of downloaded from last.fm, so it shows up faster.

- Covers for the last 8 tracks stay cached.
- If Music has no artwork for the track, or the song is from Spotify, [untitled] or another scrobbler, it falls back to the last.fm cover.
- If "prioritize animated covers" is on and last.fm has an animated cover, that replaces the local one once it loads.
- Discord's "cover from the music app" option uses the same code.

## Top albums under "About *artist*"

- scrap fetches 10 albums and drops variants of one already listed, then shows the top 3. A variant is the same name with a bracketed tag like `[Explicit]` or `(Deluxe)`, or the same name followed by credits that include the artist. Different titles like "Vol. 2" or "Vol. 1 Remixes" are kept.
- Albums without a cover from last.fm get one looked up.
- Long album and track names are left-aligned and cut off after 2 lines.

## Other changes

- The artist/album line under the track title is bigger (`.body`, 13pt, instead of `.subheadline`, 11pt).
- "Read more on last.fm" is now **More about *artist***, which opens the in-app artist page.
- Tracks reported from somewhere else now say **"Now playing from another scrobbler"** and **"Reported from last.fm. This isn't coming from scrap."**

---

# Safari scrobbling extension

scrap now includes a Safari extension that scrobbles music played on the web.

## Supported sites

| Site | Service in scrap | On by default |
| --- | --- | --- |
| soundcloud.com | SoundCloud | Yes |
| music.youtube.com | YouTube Music | Yes |
| youtube.com | YouTube | Yes |
| open.spotify.com | Spotify (web) | No, because Spotify's own last.fm connection already scrobbles its web player |
| music.apple.com | Apple Music (web) | Yes |
| untitled.stream | [untitled] (web) | Yes |

## Setup

1. Open Safari → Settings → Extensions, turn on **scrap**, and allow it on the sites above.
2. Choose which sites to scrobble in scrap's new **Settings → Safari Scrobbling** tab.

The current build isn't signed. Before the extension shows up, choose **Safari → Settings → Advanced → Show features for web developers**, then turn on **Settings → Developer → Allow unsigned extensions**. Safari turns that setting off each time it quits.

## Turning it on and off

- scrap's button in the Safari toolbar
- Right-click the menu bar icon → **Safari Scrobbling**
- **Settings → Safari Scrobbling**

## What gets scrobbled

- **YouTube:** auto-generated songs and videos from Official Artist Channels are scrobbled with the channel as the artist. Other videos are only scrobbled when the title reads "Artist - Title". Turn on **Scrobble any video anyway** to scrobble every video. Tags like (Official Video) and (Lyrics) are removed from titles.
- **SoundCloud:** the artist comes from titles written as "Artist - Title". Otherwise scrap uses the uploader's name.
- **untitled.stream:** title, artist, album and cover come from what the site reports to Safari's media controls.
- Browser tracks show up in Now Playing and on Discord like any other service. With Discord's "Music app (your artwork)" cover option, Discord shows the cover from the site.

## Discord

- Two new optional `.env` keys: `DISCORD_APPLICATION_ID_SOUNDCLOUD` and `DISCORD_APPLICATION_ID_YOUTUBE_MUSIC`.
- YouTube uses the YouTube Music ID, Spotify on the web uses the Spotify ID, untitled.stream uses `DISCORD_APPLICATION_ID_UNTITLED`, and Apple Music on the web uses `DISCORD_APPLICATION_ID`.
- Song.link and Spotify buttons work for Spotify on the web too.
- untitled.stream shows on Discord like the [untitled] app, with no buttons.

---

# Collaborations

Credits like "Drake, Future & Molly Santana" are split into separate artists in several places. The splitting rules are the same ones **Use primary artist** uses, so preserved names stay whole.

## Per-artist tabs under "About"

Collaborations get a switcher above the About section:

- **All artists** shows the combined credit.
- Each artist's tab shows that artist's own bio, play count, top albums and tracks, tags and similar artists. They're loaded the first time you open the tab.
- When last.fm has no bio for the combined credit, scrap opens on the first artist's tab.
- Long "About *artist*" headings now wrap left-aligned instead of centered.

## Artist photo collages

A collaboration's artist photo is a collage of each credited artist's photo, in credit order. It's still a square, so it fits everywhere an artist photo appears: About, artist pages, Profile charts, the chart gallery and Reports.

| Artists | Photos per column, left to right |
| --- | --- |
| 1 | 1 |
| 2 | 1 · 1 |
| 3 | 1 · 2 |
| 4 | 2 · 2 |
| 5 | 1 · 2 · 2 |
| 6 | 2 · 2 · 2 |
| 7 | 2 · 2 · 3 |
| 8 | 2 · 3 · 3 |
| 9 | 3 · 3 · 3 |

```
 2 artists      3 artists      4 artists      5 artists
┌────┬────┐    ┌────┬────┐    ┌────┬────┐    ┌───┬───┬───┐
│    │    │    │    │ 2  │    │ 1  │ 3  │    │   │ 2 │ 4 │
│ 1  │ 2  │    │ 1  ├────┤    ├────┼────┤    │ 1 ├───┼───┤
│    │    │    │    │ 3  │    │ 2  │ 4  │    │   │ 3 │ 5 │
└────┴────┘    └────┴────┘    └────┴────┘    └───┴───┴───┘
```

- Up to 9 artists are shown. There are `ceil(sqrt(count))` columns, and earlier columns get fewer photos, so the lead artists get the biggest tiles.
- Each photo is cropped to fill its tile. Tiles are separated by a thin gap that scales with the image.
- Artists without a Spotify photo are skipped, and the layout uses the photos that were found. If none are found, scrap looks up the combined credit as one name.
- Photos load in parallel. Spotify lookups are limited to about 1 per second, so a big collaboration can take a few seconds to fill in the first time. After that the photos come from the 24-hour cache.

## Shared preserved artist list

Established bands and duos with "&" or commas in their names (like "Earth, Wind & Fire", "Tyler, The Creator" or "Simon & Garfunkel") stay whole instead of being split.

- The list ships with the app in `scrap/PreservedArtists.txt` (488 names). scrap checks GitHub for a new version once a week and keeps a copy on your Mac for offline use. It only downloads the file again when it has changed (using an ETag).
- **Settings → General** shows how many names are on the list and when it was last checked, with **Check for updates now** and **View the list**.
- Your own names (**Your own artist names to keep intact**) are always available now, not only when **Use primary artist** is on. They're used together with the shared list; when several names match, the longest one wins.
- Suggestions for the shared list are welcome as pull requests.

## Discord covers for collaborations

When last.fm receives a collaboration from Apple Music, the album is often filed under the combined credit, which has no cover. For example, "Solar Eclipse" by "Drake & Don Toliver" has none, but "Solar Eclipse" by "Drake" does.

- If neither `album.getInfo` nor `track.getInfo` has a cover for the combined credit, scrap repeats both with the first credited artist and uses that cover.
- The cover is cached under the original credit, so the next play doesn't repeat the lookups.
- This also applies when the cover source is "Music app (your artwork)" and the app has no artwork.

---

# Now Playing: service icons

"Now playing from …" shows the service's logo before its name, e.g. "Now playing from [note] Apple Music". The icons are single-color template SVGs, so they follow the text color in light and dark mode.

| Service | Icon |
| --- | --- |
| Apple Music, Apple Music (web) | The note from the Apple Music logo |
| Spotify, Spotify (web) | Spotify logo |
| SoundCloud | SoundCloud logo |
| YouTube | YouTube logo |
| YouTube Music | YouTube Music logo |
| [untitled] | CD |
| Another scrobbler | last.fm logo |

The brand icons come from [Simple Icons](https://simpleicons.org) (CC0). The CD was drawn for scrap. The asset names are `ServiceAppleMusic`, `ServiceSpotify`, `ServiceSoundCloud`, `ServiceYouTube`, `ServiceYouTubeMusic` and `ServiceUntitled`, and `PlaybackService.iconName` picks the right one.

---

# Menu bar

- The menu bar window now always stays fully on screen, even when the icon sits near the edge of the screen.
- Right-click the menu bar icon to turn **Safari Scrobbling** on or off.

---

# Settings

## Support development

At the bottom of Settings → General, a "Support development" section with Ko-fi's official blue **Buy me a coffee** button. It opens https://ko-fi.com/zekkie. The button image is bundled in the app, so it doesn't contact Ko-fi until it's clicked.

---

# last.fm logo

The last.fm logo was traced from a PNG into an SVG (a single path, matching the original to within its anti-aliased edge), with a black and a white version. Both are in the asset catalog as `LastFMLogo` and `LastFMLogoWhite`. The black one is used as a template icon for "Open in last.fm" in the share menu, so macOS tints it for light and dark mode.

---

# Files

| File | Change |
| --- | --- |
| `scrap/MusicPage.swift` | **New.** `MusicItem` (last.fm URL ⇄ artist/album/track/tag), API loaders, the `.musicPages(client:)` modifier, the page window with back navigation and share button, the page view, the description sheet and the monthly chart. |
| `scrap/ProfileCharts.swift` | New chart periods (including Last 24 hours), custom-range charts, shared `chartEntries` helper, `libraryCount`, album artwork lookup. |
| `scrap/ContentView.swift` | `.musicPages` on the main window, join date, "last.fm and You", local covers, bigger metadata line, new wording, per-artist tabs, service icons. |
| `scrap/ChartGallery.swift` | `.musicPages` on the gallery, album cover lookup. |
| `scrap/ListeningDetails.swift` | Library counts on the profile, deduped top albums with cover lookup, `artistDetails(for:)` for per-artist tabs. |
| `scrap/ArtistDetails.swift` | `distinctAlbums` filter. |
| `scrap/AlbumArtwork.swift` | `LocalArtwork`, which reads covers from the Music app. |
| `scrap/AppConfiguration.swift` | The two new Discord ID keys. |
| `scrap/DiscordPresence.swift` | Per-service app IDs (including browser services), reconnecting on switch, per-app names, browser covers, lead-artist cover fallback. |
| `scrap/DiscordSettingsView.swift` | Preview uses the selected service's app name. |
| `scrapTests/MusicPageTests.swift` | **New.** Link parsing, tag links, chart scale and album dedupe tests. |
| `scrapTests/DiscordPresenceTests.swift` | App ID fallback and lead-artist cover tests. |
| `scrap/DesktopControls.swift` | Ko-fi button and shared preserved list in General settings, Safari Scrobbling tab and menu item, popover stays on screen. |
| `scrap/Assets.xcassets` | `KofiButton`, `LastFMLogo` and `LastFMLogoWhite` images. |
| `scrapSafari/` | **New.** The Safari web extension: manifest, content and page scripts, background script, toolbar popup, icons and native message handler. |
| `Shared/BrowserPlayback.swift` | **New.** Playback state shared between the extension and the app. |
| `scrap/SafariExtensionStatus.swift` | **New.** Settings → Safari Scrobbling, extension status and on/off switch. |
| `scrap/NowPlayingListener.swift` | Browser services, `PlaybackService.iconName`. |
| `scrap/PreservedArtistList.swift` | **New.** Bundled list, weekly GitHub check, offline copy. |
| `scrap/PreservedArtists.txt` | **New.** The shared preserved artist list. |
| `scrap/LastFMClient.swift` | `creditedArtists`; primary-artist splitting uses the shared list. |
| `scrap/ArtistPortrait.swift` | Collage photos for up to 9 credited artists. |
| `scrap/Assets.xcassets` | `Service…` icons for the Now playing line. |
| `scrapTests/BrowserPlaybackTests.swift` | **New.** Browser playback tests. |
| `scrapTests/scrapTests.swift` | Preserved list and collage layout tests. |
| `.github/workflows/release-macos.yml` | Writes `.env` from the `APP_ENV` secret for release builds. |
| `scrap.xcodeproj/project.pbxproj` | Version 2.0, Safari extension target. |
| `README.md` | Documents the new Discord keys. |
