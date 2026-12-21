<div align="center">
<img width="595" height="439" alt="image" src="https://github.com/user-attachments/assets/aabc56a1-eb69-4611-be68-f974a5db5960" />


# scrap for Windows (beta)

A native last.fm scrobbler for Windows, built with the Windows App SDK. Requires Windows 10 21H2 and above.

This is the `windows-app-sdk` branch. For the macOS app, see [`main`](https://github.com/swagdotsh/scrap). For iPhone, see [`ios`](https://github.com/swagdotsh/scrap/tree/ios).

[scrap website](https://scrap.swagrelated.com/)

</div>

> [!NOTE]
> Windows support is in beta and is mostly unsupported, since macOS is the main development platform.

## Features

### Scrobbling

- Scrobble songs playing in Apple Music for Windows, Spotify or iTunes to last.fm (choose which in **Settings → Services**)
- Scrobble SoundCloud, YouTube Music, YouTube, Spotify and Apple Music on the web with scrap's extension for Chrome, Edge and Firefox (see [Browser scrobbling](#browser-scrobbling))
- Update your last.fm now-playing status
- Love / unlove the currently playing track
- Queue unsuccessful scrobbles for retry
- Clean up scrobble metadata from any of them: remove album suffixes like " - Single", keep or drop "(Apple Music Edition)", and scrobble only the first artist
- Bands and duos with "&" or commas in their names (like "Earth, Wind & Fire" or "Tyler, The Creator") stay whole, from a shared list of about 500 names that scrap updates from GitHub once a week, plus your own names in **Settings → General**

### Listening & discovery

- Click any artist, album, track or tag to open its page in scrap: listeners, scrobbles and your scrobbles, tags, the description, a chart of your scrobbles over the last 12 months, popular and your top tracks and albums, tracklists, and similar artists and tracks
- See how many times you've scrobbled an artist or track
- When nothing is playing on your PC, Now Playing shows what you're playing on another device, according to last.fm
- "Now playing from" shows the service's logo
- Artist top albums & tracks and similar artists, with artist images from Spotify
- Collaborations like "Drake, Future & Molly Santana" get a tab for each artist, and a photo collage of everyone credited
- Album artwork, with optional animated covers on Now Playing
- Tag the current track or artist on last.fm

### Reports

- Weekly (Saturday to Friday), monthly and yearly reports: scrobbles vs the previous period, top artist, album and track, top tags, a listening clock showing the hours you listen most, and new artists, albums and tracks you discovered
- Monthly and yearly reports add the day you scrobbled the most; yearly reports add a month-by-month chart and the month you scrobbled the most, each with its top artist, track and album
- Open any past week, month or year from a calendar, or step through them with the arrows; your last 4 weekly reports are saved on your PC
- Notifications every 5,000 scrobbles, when you discover a new artist, and when your weekly report is ready (Fridays at 16:00 Central European Time), plus monthly and yearly reports on the first Friday after each month or year

### Your last.fm account

- Save up to 5 last.fm accounts and switch between them in **Settings → last.fm Accounts**; scrap scrobbles to the selected account
- Recent scrobbles
- Your profile with your join date, how many different artists, albums and tracks you've scrobbled, and your top artists, albums & tracks for the last 24 hours, 7 days, 30 days, 6 months, this year, 365 days or all time
- Friends' recent listening activity

### Discord Rich Presence

- Show what you're listening to on your Discord profile while scrap and the Discord desktop app are open
- Your status reads "Listening to *artist*" (or the track or app name), with the track, artist and album, the cover, and a live time bar
- Customizable text for each line using `{title}`, `{artist}`, `{album}` and `{service}`, e.g. "by {artist}" or "on {album}"
- Covers from last.fm (animated covers are frozen to a still frame) or from your music app, including custom artwork. Collaborations without a cover use the lead artist's album cover
- A Discord application for each service, so Spotify and YouTube can show as "Listening to Spotify" or "Listening to YouTube Music"
- Up to two buttons: Apple Music, Spotify, song.link, or the last.fm track, artist or album page
- Choose whether to hide your activity or keep it when music is paused
- Live preview in **Settings > Discord**

### Desktop

- Lives in the notification area (system tray) when you close the window, with a full-colour icon while you're scrobbling and a grey icon otherwise
- Right-click the tray icon to turn Discord Rich Presence or Browser Scrobbling on or off
- Open on login, with the window staying in the tray
- System, Light or Dark appearance
- In-app updates: daily checks, verified downloads and installation, plus optional automatic installation
- The bottom of the window shows whether you're connected, offline, or can't reach last.fm
- If scrap quits unexpectedly, it shows a crash report the next time it opens, which you can review and edit before reporting it on GitHub. Nothing is sent automatically

## Requirements

- **Windows 10 21H2 or above**, 64-bit (x64)
- **Apple Music for Windows** from the Microsoft Store (works whether you're subscribed or not), the **Spotify** desktop app, or **iTunes for Windows**
- A **last.fm account**
- The **Discord desktop app** (optional, for Rich Presence)

Spotify support is coming soon.

## Installing

1. Download the latest `Scrap-Windows-…-x64.zip` from [Releases](https://github.com/swagdotsh/scrap/releases) (Windows releases are marked "(Windows)")
2. Right-click the ZIP and choose **Extract All…**. Put the folder somewhere permanent, like `C:\Users\you\Apps\Scrap`
3. Open the folder and run `Scrap.exe`
4. If Windows SmartScreen says it protected your PC, click **More info > Run anyway**. scrap isn't code-signed yet.
5. Open Apple Music and play something
6. In scrap, choose **Connect Last.fm**, approve access in your browser, then return to scrap and choose **I've approved it**

That's it. Keep scrap running while you listen. Closing the window leaves it running in the notification area.

> [!IMPORTANT]
> Keep the whole extracted folder together. scrap is an unpackaged app with no installer, and `Scrap.exe` needs the files next to it.

### Discord Rich Presence

Turn it on in **Settings > Discord** (or right-click the tray icon > **Discord Rich Presence**) and keep the Discord desktop app open. Buttons only appear to other people, not on your own profile.

### Browser scrobbling

scrap comes with an extension for Chrome, Edge and Firefox that scrobbles SoundCloud, YouTube Music, YouTube, Spotify (open.spotify.com), Apple Music (music.apple.com) and [untitled] (untitled.stream). It isn't in the browsers' extension stores yet, so you load it from scrap's folder:

- **Chrome or Edge:** open `chrome://extensions` (or `edge://extensions`), turn on **Developer mode**, choose **Load unpacked** and pick the `BrowserExtension` folder next to `Scrap.exe`
- **Firefox:** open `about:debugging#/runtime/this-firefox`, choose **Load Temporary Add-on…** and pick `manifest.json` in the `BrowserExtension` folder. Then, in `about:addons`, open scrap → **Permissions** and allow the sites. Firefox removes extensions that aren't signed when it quits, so load it again after restarting Firefox

Choose which sites to scrobble in **Settings → Browser Scrobbling**, which also has a button that opens the folder. Turn browser scrobbling on or off there, from scrap's button in the browser toolbar, or by right-clicking the tray icon. Spotify is off by default, since Spotify's own last.fm connection already scrobbles its web player.

- **YouTube:** auto-generated songs and videos from Official Artist Channels are scrobbled with the channel as the artist. Other videos are only scrobbled when the title reads "Artist - Title", unless **Scrobble any video anyway** is on. Tags like (Official Video) and (Lyrics) are removed
- **SoundCloud:** titles written as "Artist - Title" are split; other tracks use the uploader's name as the artist

The extension talks to scrap through your browser's native messaging, which scrap sets up for your Windows account each time it opens. If you move or update scrap, open it once before using the extension.

### Open on login

Turn on **Settings > General > Open Scrap on login**. scrap starts in the notification area without opening its window.

### Updates

**Settings > Updates** checks for new Windows releases daily. Turn on **Automatically install verified updates** to have scrap download, verify and install them for you. Updates replace the app folder and keep your settings.

---

## Building from Source

You'll need a 64-bit Windows PC, the [.NET 10 SDK](https://learn.microsoft.com/en-us/dotnet/core/install/windows), a supported music app, and your own [last.fm API credentials](https://www.last.fm/api/account/create).

In PowerShell, clone the repository and switch branches:

```powershell
git clone https://github.com/swagdotsh/scrap.git
cd scrap
git switch windows-app-sdk
```

If `dotnet --version` does not show version 10, install the SDK with `winget install Microsoft.DotNet.SDK.10`, then open a new PowerShell window in the `scrap` folder. Create a `.env` file in that folder with:

```env
LASTFM_API_KEY=your_api_key
LASTFM_SHARED_SECRET=your_shared_secret
DISCORD_APPLICATION_ID=your_discord_application_id
DISCORD_APPLICATION_ID_SPOTIFY=optional_spotify_discord_application_id
DISCORD_APPLICATION_ID_SOUNDCLOUD=optional_soundcloud_discord_application_id
DISCORD_APPLICATION_ID_YOUTUBE_MUSIC=optional_youtube_music_discord_application_id
DISCORD_APPLICATION_ID_UNTITLED=optional_untitled_discord_application_id
SPOTIFY_CLIENT_ID=your_spotify_client_id
SPOTIFY_CLIENT_SECRET=your_spotify_client_secret
```

`DISCORD_APPLICATION_ID` is only needed for Discord Rich Presence. Create an application in the [Discord Developer Portal](https://discord.com/developers/applications) and copy its **Application ID**. The application's name is shown on Discord as the "Listening to …" heading of your activity, so name it what you want people to see (for example "Apple Music"). Without it, scrap works normally and the Discord tab says it isn't set up.

The other `DISCORD_APPLICATION_ID_…` keys are optional, so each service can show under its own name. Spotify (the app and the web player) uses `DISCORD_APPLICATION_ID_SPOTIFY`, SoundCloud uses `DISCORD_APPLICATION_ID_SOUNDCLOUD`, YouTube Music and YouTube use `DISCORD_APPLICATION_ID_YOUTUBE_MUSIC`, and [untitled] (untitled.stream) uses `DISCORD_APPLICATION_ID_UNTITLED`. Apple Music, iTunes, Apple Music on the web and any service without its own ID use `DISCORD_APPLICATION_ID`. Discord ties each connection to one application, so when you switch to a service with a different ID, scrap reconnects under the new one.

`SPOTIFY_CLIENT_ID` and `SPOTIFY_CLIENT_SECRET` are only needed for artist images. Create an app in the [Spotify Developer Dashboard](https://developer.spotify.com/dashboard) with the **Web API** enabled and copy its **Client ID** and **Client secret**. Images are saved on your PC for up to 24 hours. Without them, artists show a placeholder.

Build, test, and publish the app:

```powershell
dotnet build windows/Scrap/Scrap.csproj -p:Platform=x64
dotnet run --project windows/Scrap.Tests/Scrap.Tests.csproj
dotnet publish windows/Scrap/Scrap.csproj -c Release -p:Platform=x64 -o windows/publish
.\windows\publish\Scrap.exe
```

Keep the entire `windows/publish` folder together if you move the app.

> [!CAUTION]
> Keep `.env` gitignored. The Windows build embeds its keys inside the app instead of shipping the file, but they can still be extracted from a build you share, so don't put personal account credentials in it.

---

## Common Issues

### Nothing playing

- Make sure you're playing something in **Apple Music for Windows**, the **Spotify** desktop app or **iTunes**, and that the app is turned on in **Settings → Services**. Spotify is off by default so it doesn't duplicate Spotify's own last.fm connection
- For music in a browser, load scrap's extension (see [Browser scrobbling](#browser-scrobbling)) and check **Settings → Browser Scrobbling**, whose status line says what the extension last reported
- If Now Playing says it's playing from another device, scrap is showing what last.fm reports, usually because the app you're using is turned off in **Settings → Services**
- Pause and play again so Windows reports the track to scrap

### Connected, but songs aren't scrobbling

- Make sure the **Scrobbling** switch in settings is on
- Keep scrap running while you listen (check the notification area)
- Check your internet connection
- Use **Retry pending scrobbles** if there are queued scrobbles

### Closed the window, but scrap is still running

That's normal. Click the scrap icon in the notification area, on the right of the taskbar (you may need to click **^** to see it). To fully close it, right-click the icon and choose **Quit Scrap**.

### Discord isn't showing what I'm listening to

- Make sure it's turned on in **Settings > Discord**; the status line there says whether scrap is connected
- Use the Discord desktop app; the web version in a browser doesn't support Rich Presence
- If your activity is set to hide while paused, press play
- In Discord, make sure **Settings > Activity Privacy > Share your detected activities with others** is on

### Windows protected your PC

Click **More info > Run anyway**. This appears because scrap isn't code-signed.

### Scrap.exe won't open after moving it

Move the whole folder, not just `Scrap.exe`.

### last.fm app credentials are missing

If you're building from source, check that `.env` contains both required values, then publish again.

## Support

If you're having issues, open an [issue](https://github.com/swagdotsh/scrap/issues). Include your Windows version, scrap version, and what happened, and mention that you're using the Windows beta.

## Contributing

Contributions are welcome: bug fixes, Windows improvements, docs, etc.

1. Fork the repo
2. Create a feature branch from `windows-app-sdk`
3. Make changes
4. Open a PR into `windows-app-sdk` with a clear description and testing notes. Don't target `main`; the Windows branch stays separate.
