<div align="center">
  
<img width="792" height="494" alt="image" src="https://github.com/user-attachments/assets/d5e2f4dd-c8be-498a-96d3-5c573bc731b9" />




# scrap

An open-source native scrobbler for macOS. Requires macOS 14.6 (Sonoma) and above.

<br />

<img alt="GitHub Issues" src="https://img.shields.io/github/issues/swagdotsh/scrap?style=for-the-badge" />
<img alt="GitHub Repo stars" src="https://img.shields.io/github/stars/swagdotsh/scrap?style=for-the-badge" />
<img alt="GitHub repo size" src="https://img.shields.io/github/repo-size/swagdotsh/scrap?style=for-the-badge" />
<img alt="GitHub top language" src="https://img.shields.io/github/languages/top/swagdotsh/scrap?style=for-the-badge" />

<br />

[scrap website](https://scrap.swagrelated.com/)

</div>

> [!TIP]
> This branch covers the macOS app. Looking for another device? Each has its own branch with setup instructions:
>
> - **iPhone**: [`ios`](https://github.com/swagdotsh/scrap/tree/ios)
> - **Windows (beta)**: [`windows-app-sdk`](https://github.com/swagdotsh/scrap/tree/windows-app-sdk)

## Features

### Scrobbling

- Scrobble songs playing in Apple Music or Spotify to last.fm
- Scrobble SoundCloud, YouTube Music, YouTube, Spotify, Apple Music and [untitled] on the web (untitled.stream) in Safari with scrap's Safari extension, and turn it on or off from the Safari toolbar or the menu bar
- Update your last.fm now-playing status
- Queue unsuccessful scrobbles for retry

### Listening & discovery

- See how many times you've scrobbled an artist or track
- Artist biographies, tags & similar artists
- Collaborations (like "Drake, Future & Molly Santana") get a switcher in the About section: **All artists** shows the combined credit, and each artist's tab shows their own bio, play count, top albums & tracks, tags and similar artists. When last.fm has no bio for the combined credit, scrap opens on the first artist's tab
- Collaborations show a collage of up to 9 credited artists' photos everywhere in scrap (2 side by side; 3 as one on the left and two stacked on the right; more in up to 3 columns), falling back to the combined credit's photo. Splitting follows the same rules and preserved names as **Use primary artist**
- Established bands and duos with "&" or commas in their names (like "Earth, Wind & Fire", "Tyler, The Creator" or "Simon & Garfunkel") stay whole, using a shared list of 400+ acts in [`scrap/PreservedArtists.txt`](scrap/PreservedArtists.txt). scrap checks it for changes on GitHub once a week and keeps a copy on your Mac for offline use. Add your own names in **Settings → General**; suggestions for the shared list are welcome as pull requests
- Artist top albums & tracks
- Album artwork and links to last.fm
- Weekly (Saturday to Friday), monthly and yearly reports: scrobbles vs the previous period, top artist, album and track, top tags, a listening clock showing the hours you listen most, and new artists, albums and tracks you discovered
- Monthly and yearly reports add the day you scrobbled the most; yearly reports add a month-by-month chart and the month you scrobbled the most, each with its top artist, track and album
- Open any past week, month or year from a calendar; your last 4 weekly reports are saved on your Mac
- Notifications every 5,000 scrobbles, when you discover a new artist, and when your weekly report is ready (Fridays at 16:00 Central European Time), plus monthly and yearly reports on the first Friday after each month or year

### Your last.fm account

- Save up to 5 last.fm accounts and switch between them in **Settings → last.fm Accounts**; scrap scrobbles to the selected account
- Recent scrobbles
- Top artists, albums & tracks for the last 7 days, 30 days, 365 days or all time, with a top 50 gallery for each
- Friends' recent listening activity
- Love / unlove the currently playing track
- Tag the current song or artist on last.fm from the macOS menu bar’s right-click menu; view your tags and community tags before applying up to 10 new tags

### Discord Rich Presence

- Show what you're listening to on your Discord profile while scrap and the Discord desktop app are open
- Your status reads "Listening to *artist*" (or the track or app name), with the track, artist and album, the cover, and a live time bar
- Customizable text for each line using `{title}`, `{artist}`, `{album}` and `{service}`, e.g. "by {artist}" or "on {album}"
- Covers from last.fm (animated covers are frozen to a still frame) or from your music app, including custom artwork. When last.fm has no cover for a collaboration, scrap uses the first artist's album cover
- Up to two buttons: Apple Music, Spotify, song.link, or the last.fm track, artist or album page
- Choose whether to hide your activity or keep it when music is paused
- Use the same settings everywhere or separate settings for Apple Music, Spotify and [untitled], or hide your activity for a service entirely
- Live preview in **Preferences > Discord**

### Desktop controls

- Menu bar access, with a filled icon while you're scrobbling and an outlined icon otherwise; the menu bar window stays fully on screen wherever the icon sits
- Right-click the menu bar icon to turn Discord Rich Presence or Safari scrobbling on or off, or open Settings
- Optional Dock icon
- Open on logon, with scrobbling initialized even when no window opens
- System, Light, or Dark appearance and adjustable menu bar background opacity in Settings → General
- In-app macOS updates with Sparkle: daily checks, verified downloads, installation and relaunch, plus optional automatic installation

## Requirements

- **macOS 14.6 (Sonoma) or above**
- **Apple silicon or Intel Mac** (universal build means works for both, but mayyy not be supported forever!)
- **Apple Music or Spotify** for playback
- A **last.fm account**
- The **Discord desktop app** (optional, for Rich Presence)

## Setting Up

1. Download `scrap-v1.6-universal.zip` from [Releases](https://github.com/swagdotsh/scrap/releases) (or get it from the [website](https://scrap.swagrelated.com/) that works too)
2. Extract the ZIP and drag `Scrap.app` into your Applications folder
3. Open scrap
4. Open Apple Music and play something
5. Allow scrap to access Music when macOS asks
6. Click **Connect last.fm**, approve access in your browser, then return to scrap and click **I've approved it**

That's it. Keep scrap running while you listen.

To scrobble Spotify, enable it in **Preferences → Services**. Spotify is off by default so it does not duplicate an existing Spotify–last.fm connection.

To scrobble [untitled], enable it in **Preferences → Services** and allow scrap in **System Settings > Privacy & Security > Accessibility** when prompted. scrap uses the [untitled] project name as the last.fm album name. [untitled] is off by default.

To scrobble music in Safari, open Safari → Settings → Extensions, turn on **scrap**, and allow it on soundcloud.com, music.youtube.com, youtube.com, open.spotify.com, music.apple.com and untitled.stream. Choose sites in **Settings → Safari Scrobbling**. Spotify is off by default because Spotify's own last.fm connection already scrobbles its web player. Turn Safari scrobbling off or on from scrap's button in the Safari toolbar, or right-click the menu bar icon → **Safari Scrobbling**. The current build isn't signed, so first choose **Safari → Settings → Advanced → Show features for web developers**, then turn on **Settings → Developer → Allow unsigned extensions**. Safari turns that setting off each time it quits. YouTube scrobbles auto-generated songs and videos from Official Artist Channels as they are, and other videos only when the title reads "Artist - Title" (turn on **Scrobble any video anyway** to scrobble every video); on SoundCloud, scrap takes the artist from titles written as "Artist - Title" and otherwise uses the uploader's name.

To show your listening activity on Discord, turn it on in **Preferences → Discord** (or right-click the menu bar icon → **Discord Rich Presence**) and keep the Discord desktop app open. Buttons only appear to other people, not on your own profile.

> [!IMPORTANT]
> The current macOS build isn't signed (because it's kinda 200$ a year). If macOS blocks it, go to **System Settings > Privacy & Security > Open Anyway** after trying to open it.
>
> Visit [Apple Support](https://support.apple.com/en-gb/102445) for more info.

---

## Updates

Starting with 1.4, **Settings → Updates** can download and install updates inside scrap. Daily checks are enabled by default; automatic download and installation can be enabled there too. Earlier versions need one final manual update to get this feature.

Maintainers: see [Preparing and publishing updates](docs/updates.md) for the signed release and feed workflow.

## Building from Source

You'll need **Xcode 27** and your own [last.fm API credentials](https://www.last.fm/api/account/create).

1. Clone the repo
2. Create a `.env` file in the project root:

```env
LASTFM_API_KEY=your_api_key
LASTFM_SHARED_SECRET=your_shared_secret
DISCORD_APPLICATION_ID=your_discord_application_id
DISCORD_APPLICATION_ID_SPOTIFY=your_spotify_discord_application_id
DISCORD_APPLICATION_ID_UNTITLED=your_untitled_discord_application_id
DISCORD_APPLICATION_ID_SOUNDCLOUD=your_soundcloud_discord_application_id
DISCORD_APPLICATION_ID_YOUTUBE_MUSIC=your_youtube_music_discord_application_id
SPOTIFY_CLIENT_ID=your_spotify_client_id
SPOTIFY_CLIENT_SECRET=your_spotify_client_secret
```

   `DISCORD_APPLICATION_ID` is only needed for Discord Rich Presence. Create an application in the [Discord Developer Portal](https://discord.com/developers/applications) and copy its **Application ID**. The application's name is shown on Discord as the "Listening to …" heading of your activity, so name it what you want people to see (for example "Apple Music"). Without it, scrap works normally and the Discord tab says it isn't set up.

   `DISCORD_APPLICATION_ID_SPOTIFY`, `DISCORD_APPLICATION_ID_UNTITLED`, `DISCORD_APPLICATION_ID_SOUNDCLOUD` and `DISCORD_APPLICATION_ID_YOUTUBE_MUSIC` are optional. YouTube uses the YouTube Music ID, Spotify on the web uses the Spotify ID, untitled.stream uses the [untitled] ID and Apple Music on the web uses `DISCORD_APPLICATION_ID`. Set them to separate Discord applications (for example named "Spotify" and "[untitled]") so your activity says what you're actually listening on. Music from a service without its own ID uses `DISCORD_APPLICATION_ID`.

   `SPOTIFY_CLIENT_ID` and `SPOTIFY_CLIENT_SECRET` are only needed for artist images. Create an app in the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard) with the **Web API** enabled and copy its **Client ID** and **Client secret**. Images are saved on your Mac for up to 24 hours. Without them, artists show a placeholder.

3. Open `scrap.xcodeproj` in Xcode
4. Select the `scrap` scheme and your Mac as the destination
5. Build and run

The build copies the last.fm app configuration into the app bundle. People using your build connect their own last.fm accounts.

> [!CAUTION]
> Keep `.env` gitignored. The build includes its contents in the app bundle, so don't put personal account credentials in it.

---

## Common Issues

### Nothing playing

- Make sure you're playing something in an enabled app (Apple Music or Spotify)
- Check **System Settings -> Privacy & Security -> Automation**
- Allow scrap to access Music

### Connected, but songs aren't scrobbling

- Make sure scrobbling isn't paused
- Keep scrap running while you listen
- Check your internet connection
- Use **Retry pending** if there are queued scrobbles

### Closed the window, but scrap is still running

That's normal. You can access it from the music-note icon in the menu bar.

To fully close it, choose **Quit scrap** from the menu.

### Discord isn't showing what I'm listening to

- Make sure it's turned on in **Preferences → Discord**; the status line there says whether scrap is connected
- Use the Discord desktop app; the web version in a browser doesn't support Rich Presence
- Check that **Show activity while playing from…** is on for the service you're using
- If your activity is set to hide while paused, press play
- In Discord, make sure **Settings → Activity Privacy → Share your detected activities with others** is on

### last.fm app credentials are missing

If you're building from source, check that `.env` contains both required values, then rebuild the app.

## Support

If you're having issues, open an [issue](https://github.com/swagdotsh/scrap/issues). Include your macOS version, scrap version, and what happened. For the iPhone or Windows versions, see the support section on their branch.

## Contributing

Contributions are welcome: bug fixes, platform improvements, docs, etc.

See [CONTRIBUTING.md](CONTRIBUTING.md) for setup, platform branches, testing, and pull request guidance.

Suggested workflow:

1. Fork the repo
2. Create a feature branch
3. Make changes
4. Open a PR with a clear description and testing notes
