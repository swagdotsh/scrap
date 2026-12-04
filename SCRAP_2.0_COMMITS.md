# scrap 2.0: every commit

Every commit made for scrap 2.0, from the first 2.0 commit on 25 Nov 2026 to the latest work on `artist-tabs` (2 Dec 2026), in order. Mac commits come first, then the iPhone (`ios` branch) commits made the same week.

For a feature-by-feature description of what 2.0 does, see [`SCRAP_2.0.md`](SCRAP_2.0.md).

## At a glance

| Date | Commit | Branch / PR | Summary |
| --- | --- | --- | --- |
| 25 Nov | `82fec5a` | `scrap2.0` → PR #14 | In-app music pages, monthly charts, profile stats, new chart periods, per-service Discord IDs, local Apple Music covers |
| 25 Nov | `d9b3206` | merge PR #14 | scrap 2.0 |
| 25 Nov | `8713abc` | `scrap2.0-extras` → PR #15 | Last 24 hours period, version 2.0, Ko-fi button, last.fm logo, `SCRAP_2.0.md` |
| 25 Nov | `94d64bc` | merge PR #15 | scrap 2.0 extras |
| 25 Nov | `4592298` | `ci-build-macos` → PR #16 | macOS build and test workflow |
| 25 Nov | `5779221` | `ci-build-macos` → PR #16 | Build check on the Xcode 27 runner |
| 25 Nov | `59476bd` | `ci-build-macos` → PR #16 | Build check signs tests ad hoc |
| 25 Nov | `7d6e906` | merge PR #16 | Add macOS build check |
| 1 Dec | `b269bca` | `artist-tabs` → PR #18 | Safari scrobbling extension, per-artist tabs, first-artist photos, popover stays on screen |
| 1 Dec | `d67b36e` | merge PR #18 | Merged into `main` |
| 1 Dec | `27ee3d6` | `artist-tabs` → PR #19 | Shared preserved artist list, updated weekly from GitHub |
| 2 Dec | `b2aa713` | `artist-tabs` → PR #19 | Release workflow writes `.env` from the `APP_ENV` secret |
| 2 Dec | `3ba496a` | squash of PR #19 on `origin/main` | Shared preserved artist list, release `.env` from secret |
| 2 Dec | `372bd14` | `artist-tabs` | Collage photos for collaborations, left-aligned About headings |
| 2 Dec | `bdaff4c` | `artist-tabs` | Artist collages for up to 9 credited artists |
| 2 Dec | `9f71ac9` | `artist-tabs` | Service icons in the Now playing line |
| 2 Dec | `74168b5` | `artist-tabs` | Discord covers fall back to the lead artist's album for collaborations |

---

# Mac

## `82fec5a` · 25 Nov · scrap 2.0: the big one

> in-app artist, album, track and tag pages, monthly scrobble charts, join date, last.fm and You stats, Last 6 months and calendar year chart periods, per-app Discord application IDs for Spotify and [untitled], local Apple Music covers, deduped top albums, bigger now playing metadata, another scrobbler wording

13 files, +1,378 / −59. Merged as PR #14 (`d9b3206`).

**In-app music pages** (new `scrap/MusicPage.swift`, ~1,000 lines)
- Every last.fm `/music/...` and `/tag/...` link in Now Playing, Scrobbles, Reports, Profile charts and the chart gallery opens an in-app page instead of the browser, through SwiftUI's `openURL`.
- Pages open in a separate resizable window (560×720) with **Back** (⌘[) and **Share** (whose first item is **Open in last.fm**).
- Each page has a header, artwork, **Listeners / Scrobbles / Your scrobbles** stats, tags, an About section with **View more**, and lists that show 5 entries and expand to 10.
- Artist pages: popular tracks and albums, your top tracks and albums by the artist, similar artists.
- Album pages: tracklist with durations, "More by *artist*".
- Track pages: similar tracks.
- Tag pages: popular and your top artists, albums and tracks, similar tags.

**"Your scrobbles" chart**
- 12 monthly bars from `user.getWeekly*Chart`, busiest month highlighted, scale of at most three values. Months are cached for the session; the current month refreshes after 10 minutes.

**Profile**
- **Joined** date under the scrobble count.
- **last.fm and You** row: distinct artists, albums and tracks.
- New chart periods: **Last 6 months** and the current calendar year.

**Discord**
- New optional `.env` keys `DISCORD_APPLICATION_ID_SPOTIFY` and `DISCORD_APPLICATION_ID_UNTITLED`, falling back to `DISCORD_APPLICATION_ID`. scrap reconnects under the new ID when you switch services. The settings preview shows the right app name.

**Now Playing**
- Covers for Apple Music tracks are read from the Music app (`LocalArtwork`), with the last 8 cached.
- Top albums under "About *artist*" drop `[Explicit]` / `(Deluxe)`-style variants and look up missing covers.
- The artist/album line is bigger (`.body`).
- "Read more on last.fm" is now **More about *artist***.
- Tracks from elsewhere say **Now playing from another scrobbler**.

**Tests:** new `scrapTests/MusicPageTests.swift` (link parsing, chart scale, album dedupe), Discord app ID fallback tests.

**Files:** `MusicPage.swift` (new), `ContentView.swift`, `ProfileCharts.swift`, `DiscordPresence.swift`, `DiscordSettingsView.swift`, `AlbumArtwork.swift`, `ArtistDetails.swift`, `ChartGallery.swift`, `ListeningDetails.swift`, `AppConfiguration.swift`, `README.md`, tests.

## `8713abc` · 25 Nov · scrap 2.0 extras

> Last 24 hours period, version 2.0, Ko-fi button, last.fm logo in share menu, changes doc

11 files, +292 / −21. Merged as PR #15 (`94d64bc`).

- **Last 24 hours** chart period, built from `user.getWeekly*Chart` over exactly the last 24 hours.
- Version bumped to **2.0** in the Xcode project.
- **Support development** section in Settings → General with Ko-fi's **Buy me a coffee** button (`KofiButton` asset, bundled so nothing loads until it's clicked).
- last.fm logo traced to SVG (`LastFMLogo`, `LastFMLogoWhite`) and used as the template icon for **Open in last.fm** in the share menu.
- Added `SCRAP_2.0.md`, the changes doc.

## `4592298` · 25 Nov · Add macOS build and test check

New `.github/workflows/build-macos.yml` (65 lines) that builds scrap and runs the tests on pushes and pull requests to `main`, and on demand.

## `5779221` · 25 Nov · Build check: use the xcode-27 runner and Xcode 27.2

Moved the workflow to the Xcode 27 runner and selected Xcode 27.2.

## `59476bd` · 25 Nov · Build check: sign tests ad hoc

The test step signs ad hoc so it can run without a signing identity in CI.

The three CI commits were merged as PR #16 (`7d6e906`).

## `b269bca` · 1 Dec · Safari extension, per-artist tabs, first-artist photos, popover on screen

> Safari scrobbling extension, per-artist tabs for collaborations, first-artist photos, menu bar popover stays on screen

33 files, +1,347 / −70. Merged as PR #18 (`d67b36e`).

**Safari scrobbling extension** (new `scrapSafari/` target)
- Web extension with manifest, content script, page script, background script, toolbar popup, icons and native message handler (`SafariWebExtensionHandler.swift`).
- Scrobbles SoundCloud, YouTube Music, YouTube and Apple Music on the web, plus Spotify on the web (off by default, since Spotify already scrobbles its web player).
- YouTube: auto-generated songs and Official Artist Channel videos use the channel as the artist; other videos only when titled "Artist - Title", unless **Scrobble any video anyway** is on. Tags like (Official Video) are stripped.
- SoundCloud: "Artist - Title" titles, otherwise the uploader.
- New `Shared/BrowserPlayback.swift` for playback state shared between the extension and the app.
- New **Settings → Safari Scrobbling** tab (`SafariExtensionStatus.swift`) and a **Safari Scrobbling** item when you right-click the menu bar icon.
- Browser services show in Now Playing and on Discord. New optional `.env` keys `DISCORD_APPLICATION_ID_SOUNDCLOUD` and `DISCORD_APPLICATION_ID_YOUTUBE_MUSIC`.
- App group entitlements and Info.plist entries so the app and the extension share data.

**Collaborations**
- Credits like "Drake, Future & Molly Santana" are split using the same rules as **Use primary artist** (`creditedArtists` in `LastFMClient.swift`).
- A switcher above About: **All artists** plus one tab per artist with their own bio, play count, top albums and tracks, tags and similar artists. If last.fm has no bio for the combined credit, the first artist's tab opens.
- Collaborations use the first artist's photo (replaced by collages in `372bd14`).

**Menu bar**
- The popover always stays fully on screen, even when the icon is near the edge.

**Tests:** new `BrowserPlaybackTests.swift`, splitting tests in `scrapTests.swift`.

## `27ee3d6` · 1 Dec · Shared preserved artist list, updated weekly from GitHub

7 files, +682 / −23. Shipped in PR #19 (squashed as `3ba496a` on `origin/main`).

- New `scrap/PreservedArtists.txt`: bands and duos whose names contain "&" or commas ("Earth, Wind & Fire", "Tyler, The Creator") that should never be split.
- New `scrap/PreservedArtistList.swift`: uses the bundled list, checks GitHub for a new version once a week, downloads only when the ETag changes, and keeps an offline copy.
- Settings → General shows the list size and last check, with **Check for updates now** and **View the list**.
- Your own preserved names now work even when **Use primary artist** is off. They're combined with the shared list, and the longest match wins.
- Tests for the list and matching.

## `b2aa713` · 2 Dec · Release workflow: write .env from the APP_ENV secret

`.github/workflows/release-macos.yml` writes `.env` from the `APP_ENV` repository secret before building, so release builds get the Discord and Spotify keys. Shipped in PR #19.

## `372bd14` · 2 Dec · Collage photos for collaborations, left-aligned About headings

- A collaboration's artist photo becomes a collage of each credited artist's photo, in credit order, instead of only the first artist's (`ArtistPortrait.swift`).
- Long "About *artist*" headings wrap left-aligned instead of centered.

## `bdaff4c` · 2 Dec · Artist collages for up to 9 credited artists

- Collages support up to 9 artists, in `ceil(sqrt(count))` columns. Earlier columns get fewer photos, so the lead artists get the biggest tiles (2 → 1·1, 3 → 1·2, 5 → 1·2·2, 9 → 3·3·3).
- Artists without a photo are skipped. If none are found, scrap looks up the combined credit.
- Layout tests in `scrapTests.swift`.

## `9f71ac9` · 2 Dec · Service icons in the Now playing line

- "Now playing from …" shows the service's logo before its name.
- New template SVG assets: `ServiceAppleMusic`, `ServiceSpotify`, `ServiceSoundCloud`, `ServiceYouTube`, `ServiceYouTubeMusic` (from Simple Icons, CC0) and `ServiceUntitled` (a CD). Another scrobbler uses the last.fm logo.
- `PlaybackService.iconName` picks the icon.

## `74168b5` · 2 Dec · Discord covers fall back to the lead artist's album

- When neither `album.getInfo` nor `track.getInfo` has a cover for a combined credit (e.g. "Solar Eclipse" by "Drake & Don Toliver"), scrap retries both with the first credited artist.
- The cover is cached under the original credit. This also applies when the cover source is the music app and it has no artwork.
- New tests in `DiscordPresenceTests.swift`.

---

# iPhone (`ios` branch)

## `989cf98` · 25 Nov · scrap 2.0: added item sheets and updated profiles

> fixed reports tab listening clock too and added new periods for scrobbles

9 files, +1,017 / −64. New `scrap/MusicPage.swift` with in-app item sheets for artists, albums and tracks; profile updates; new periods for scrobbles; the Reports listening clock is fixed.

## `68381bd` · 25 Nov · fix now playing title alignment

One-line fix in `NowPlayingView.swift`.

## `eadbebe` · 25 Nov · remove comments

Removed code comments from 9 files (−60 lines).

## `8459f56` · 25 Nov · sign-in, collapsible charts, scrobbled-as info

> auto-close last.fm sign-in, collapsible top 3 charts on artist pages, show scrobbled-as artist info on Now Playing

- The last.fm sign-in sheet closes on its own once you've signed in.
- Top 3 charts on artist pages can be collapsed.
- Now Playing shows info for the artist the track was scrobbled as.

## `98ad596` · 25 Nov · in-app tag pages

Tag pages with popular and your top artists, tracks and albums, similar tags, a description and a scrobble chart (`MusicPage.swift`, +136).

## `c9f1d5b` · 25 Nov · another scrobbler wording

Now Playing says the track comes from another scrobbler, not scrap.

## `f438894` · 25 Nov · primary artist exceptions, EP description, license

- Your primary artist exceptions can be edited in Settings.
- New EP description.
- `LICENSE` and the Settings bundle license now name Adonis Zander.

## `0250494` · 25 Nov · widgets

- Listening activity widget is grid-only.
- Widgets use dashes instead of dots.

## `51438dc` · 25 Nov · Ko-fi, last 24 hours, last.fm logo

- Ko-fi button in Settings.
- **Last 24 hours** profile period.
- last.fm logo in the share sheet.

## `701d93e` · 25 Nov · CI build check for the ios branch

New `.github/workflows/ios-build.yml`.

## `79cb3b3` · 25 Nov · run iOS CI on the Xcode 27 runner

Moved the iOS workflow to the Xcode 27 runner.

## `4974036` · 25 Nov · Update image in README.md

Replaced the screenshot in the iPhone README.

---

# Notes

- **Not yet merged:** `372bd14`, `bdaff4c`, `9f71ac9` and `74168b5` are on `artist-tabs` (pushed to `origin/artist-tabs`) but not in `main`.
- **Local `main` is behind:** your local `main` stops at `7d6e906`. `origin/main` also has PR #18 (`d67b36e`) and PR #19 (`3ba496a`).
- **`backup/artist-tabs-before-trailer-fix`** holds earlier copies of the 2 Dec commits (`5266203`, `06b1c33`, `c6e390a`, `7ef6125`, `8ed6979`) with the same changes and different commit metadata. They aren't listed separately above.
- **Uncommitted on `artist-tabs`:** browser covers. Now Playing and Discord ("Music app" cover source, and as a fallback when last.fm has none) use the cover or thumbnail Safari shows for SoundCloud, YouTube Music and YouTube. The extension now reads SoundCloud's badge artwork at 500×500, YouTube Music's player thumbnail and YouTube's `hqdefault` thumbnail. The README describes collages and the Discord collaboration fallback.
