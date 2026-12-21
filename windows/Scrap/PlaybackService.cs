namespace Scrap;

public enum PlaybackService { AppleMusic, Spotify, ITunes, SoundCloud, YouTubeMusic, YouTube, SpotifyWeb, AppleMusicWeb, UntitledWeb }

/// Which music apps and sites scrap scrobbles. Spotify (the app and open.spotify.com) is off by default so it doesn't
/// duplicate an existing Spotify–last.fm connection.
public sealed record ServiceSettings(bool AppleMusic = true, bool Spotify = false, bool ITunes = true,
    bool SoundCloud = true, bool YouTubeMusic = true, bool YouTube = true, bool SpotifyWeb = false, bool AppleMusicWeb = true,
    bool ScrobbleAnyYouTubeVideo = false, bool UntitledWeb = true)
{
    public bool IsEnabled(PlaybackService service) => service switch
    {
        PlaybackService.AppleMusic => AppleMusic,
        PlaybackService.Spotify => Spotify,
        PlaybackService.ITunes => ITunes,
        PlaybackService.SoundCloud => SoundCloud,
        PlaybackService.YouTubeMusic => YouTubeMusic,
        PlaybackService.YouTube => YouTube,
        PlaybackService.SpotifyWeb => SpotifyWeb,
        PlaybackService.AppleMusicWeb => AppleMusicWeb,
        _ => UntitledWeb
    };

    public bool AnyAppEnabled => AppleMusic || Spotify || ITunes;
}

public static class PlaybackServices
{
    public static readonly PlaybackService[] All = [PlaybackService.AppleMusic, PlaybackService.Spotify, PlaybackService.ITunes,
        PlaybackService.SoundCloud, PlaybackService.YouTubeMusic, PlaybackService.YouTube, PlaybackService.SpotifyWeb, PlaybackService.AppleMusicWeb, PlaybackService.UntitledWeb];
    public static readonly PlaybackService[] Browser = [PlaybackService.SoundCloud, PlaybackService.YouTubeMusic, PlaybackService.YouTube,
        PlaybackService.SpotifyWeb, PlaybackService.AppleMusicWeb, PlaybackService.UntitledWeb];

    public static bool IsBrowser(this PlaybackService service) => Array.IndexOf(Browser, service) >= 0;

    public static string Name(this PlaybackService service) => service switch
    {
        PlaybackService.AppleMusic => "Apple Music",
        PlaybackService.Spotify => "Spotify",
        PlaybackService.ITunes => "iTunes",
        PlaybackService.SoundCloud => "SoundCloud",
        PlaybackService.YouTubeMusic => "YouTube Music",
        PlaybackService.YouTube => "YouTube",
        PlaybackService.SpotifyWeb => "Spotify (web)",
        PlaybackService.AppleMusicWeb => "Apple Music (web)",
        _ => "[untitled]"
    };

    /// The name the browser extension uses for a site, as in the Mac app's BrowserPlayback.
    public static string? BrowserKey(this PlaybackService service) => service switch
    {
        PlaybackService.SoundCloud => "soundCloud",
        PlaybackService.YouTubeMusic => "youTubeMusic",
        PlaybackService.YouTube => "youTube",
        PlaybackService.SpotifyWeb => "spotifyWeb",
        PlaybackService.AppleMusicWeb => "appleMusicWeb",
        PlaybackService.UntitledWeb => "untitledWeb",
        _ => null
    };

    public static PlaybackService? FromBrowserKey(string? key) => Browser.Cast<PlaybackService?>().FirstOrDefault(s => s!.Value.BrowserKey() == key);

    /// The icon shown before the service's name in "Now playing from …". iTunes uses the Apple Music note.
    public static string IconName(this PlaybackService service) => service switch
    {
        PlaybackService.AppleMusic or PlaybackService.AppleMusicWeb or PlaybackService.ITunes => "AppleMusic",
        PlaybackService.Spotify or PlaybackService.SpotifyWeb => "Spotify",
        PlaybackService.SoundCloud => "SoundCloud",
        PlaybackService.YouTubeMusic => "YouTubeMusic",
        PlaybackService.UntitledWeb => "Untitled",
        _ => "YouTube"
    };

    /// The service behind a Windows media session, from its app ID: "AppleInc.AppleMusicWin_…!App",
    /// "Spotify.exe" (spotify.com installer) or "SpotifyAB.SpotifyMusic_…!Spotify" (Microsoft Store).
    public static PlaybackService? FromAppId(string? appId)
    {
        if (string.IsNullOrEmpty(appId)) return null;
        if (appId.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)) return PlaybackService.AppleMusic;
        if (appId.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return PlaybackService.Spotify;
        if (appId.Contains("iTunes", StringComparison.OrdinalIgnoreCase)) return PlaybackService.ITunes;
        return null;
    }

    /// Picks the player to follow. A playing app wins over a paused one. Among equals, the app scrap was already
    /// following is kept, so two apps don't steal the track from each other; otherwise the order of `All`.
    public static T? Choose<T>(IEnumerable<T> candidates, Func<T, PlaybackService> service, Func<T, bool> playing,
        ServiceSettings settings, PlaybackService? previous) where T : class =>
        candidates.Where(c => settings.IsEnabled(service(c)))
            .OrderByDescending(playing)
            .ThenByDescending(c => service(c) == previous)
            .ThenBy(c => Array.IndexOf(All, service(c)))
            .FirstOrDefault();
}
