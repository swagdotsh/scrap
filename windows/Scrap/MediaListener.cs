using System.Security.Cryptography;
using Windows.Media.Control;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Scrap;

/// Follows the enabled music apps and sites: Apple Music and Spotify through Windows' media controls, iTunes through
/// its scripting interface, and websites through scrap's browser extension (see BrowserPlayback).
public sealed class MediaListener
{
    private sealed record Candidate(PlaybackService Service, bool Playing, GlobalSystemMediaTransportControlsSession? Session, ITunesPlayer.Snapshot? ITunes, BrowserPlayback? Browser = null);

    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private readonly ITunesPlayer itunes = new();
    private string? previousSource;
    private double previousPosition;
    private PlayingTrack? previousTrack;
    private string? itunesArtworkHash;
    private IRandomAccessStreamReference? itunesArtwork, browserArtwork;
    private Uri? browserArtworkUrl;
    public ServiceSettings Services { get; set; } = new();
    public MetadataCleanup Cleanup { get; set; } = MetadataCleanup.Defaults;
    /// The app the current track comes from.
    public PlaybackService? Source { get; private set; }
    public IRandomAccessStreamReference? Thumbnail { get; private set; }
    /// The cover or thumbnail the website shows, for tracks from the browser extension.
    public Uri? ArtworkUrl { get; private set; }
    /// The site's ID for the track (like "spotify:track:…" on open.spotify.com), for tracks from the browser extension.
    public string? TrackId { get; private set; }
    /// What the browser extension reported last, including sites that aren't scrobbled, for Settings.
    public IReadOnlyList<BrowserPlayback> BrowserPlaybacks { get; private set; } = [];
    /// The playback position in seconds, extrapolated from the player's last timeline update while playing.
    public double Position { get; private set; }

    public async Task<(PlayingTrack? Track, bool Playing, bool Restarted)> ReadAsync()
    {
        manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var candidates = new List<Candidate>();
        foreach (var candidate in manager.GetSessions())
        {
            if (PlaybackServices.FromAppId(candidate.SourceAppUserModelId) is not { } service || !Services.IsEnabled(service)) continue;
            try { candidates.Add(new(service, candidate.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, candidate, null)); }
            catch { }
        }
        if (Services.ITunes && await itunes.ReadAsync() is { } snapshot) candidates.Add(new(PlaybackService.ITunes, snapshot.Playing, null, snapshot));
        BrowserPlaybacks = BrowserPlaybackStore.IsEnabled() ? BrowserPlaybackStore.Load() : [];
        foreach (var playback in BrowserPlaybacks)
        {
            // YouTube videos that don't look like music are skipped unless "Scrobble any video anyway" is on.
            if (playback.PlaybackService is not { } service || !Services.IsEnabled(service) || playback.IsMusic == false && !Services.ScrobbleAnyYouTubeVideo) continue;
            candidates.Add(new(service, playback.IsPlaying, null, null, playback));
        }
        var chosen = PlaybackServices.Choose(candidates, c => c.Service, c => c.Playing, Services, Source);
        if (chosen == null) { previousTrack = null; previousSource = null; Source = null; Thumbnail = null; ArtworkUrl = null; TrackId = null; Position = 0; return (null, false, false); }
        ArtworkUrl = null; TrackId = null;

        string title, artist, album, sourceId;
        double duration, position;
        if (chosen.Session is { } session)
        {
            var metadata = await session.TryGetMediaPropertiesAsync();
            var timeline = session.GetTimelineProperties();
            (title, artist, album) = (metadata.Title, metadata.Artist, metadata.AlbumTitle);
            duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
            position = (timeline.Position - timeline.StartTime).TotalSeconds;
            sourceId = session.SourceAppUserModelId;
            Thumbnail = metadata.Thumbnail;
            var sinceUpdate = (DateTimeOffset.Now - timeline.LastUpdatedTime).TotalSeconds;
            Position = Math.Max(0, chosen.Playing && sinceUpdate > 0 && (duration <= 0 || position + sinceUpdate <= duration) ? position + sinceUpdate : position);
        }
        else if (chosen.Browser is { } playback)
        {
            (title, artist, album) = (playback.Title, playback.Artist, playback.Album);
            duration = playback.Duration ?? 0;
            position = Position = playback.Position;
            // The track's ID tells two plays of the same song on a site apart from a change of source.
            sourceId = "browser:" + playback.Service;
            ArtworkUrl = playback.ArtworkUrl;
            TrackId = playback.Id;
            if (ArtworkUrl != browserArtworkUrl) { browserArtworkUrl = ArtworkUrl; browserArtwork = ArtworkUrl == null ? null : RandomAccessStreamReference.CreateFromUri(ArtworkUrl); }
            Thumbnail = browserArtwork;
        }
        else
        {
            var song = chosen.ITunes!;
            (title, artist, album) = (song.Title, song.Artist, song.Album);
            duration = song.Duration ?? 0;
            position = Position = song.Position;
            sourceId = "iTunes";
            Thumbnail = await ITunesArtworkAsync(song.Artwork);
        }
        Source = chosen.Service;
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
        { previousTrack = null; return (null, false, false); }
        var track = Cleanup.Apply(MediaMetadata.Normalize(sourceId, title, artist, album ?? "", duration > 0 ? duration : null), sourceId);
        var same = previousTrack?.Title == track.Title && previousTrack?.Artist == track.Artist && previousTrack?.Album == track.Album;
        var restarted = previousSource != null && previousSource != sourceId || same && duration > 0 && previousPosition >= duration - 3 && position < 3;
        previousTrack = track; previousPosition = position; previousSource = sourceId;
        return (track, chosen.Playing, restarted);
    }

    /// iTunes hands over artwork as image data. It's written to a temporary file so it can be opened as often
    /// as the window and Discord need it.
    private async Task<IRandomAccessStreamReference?> ITunesArtworkAsync(byte[]? data)
    {
        if (data == null || data.Length == 0) { itunesArtworkHash = null; return itunesArtwork = null; }
        var hash = Convert.ToHexString(SHA256.HashData(data))[..16];
        if (hash == itunesArtworkHash) return itunesArtwork;
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "scrap-itunes-artwork");
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.GetFiles(folder)) try { File.Delete(old); } catch { }
            var path = Path.Combine(folder, hash + ".img");
            await File.WriteAllBytesAsync(path, data);
            itunesArtwork = RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(path));
            itunesArtworkHash = hash;
        }
        catch { itunesArtwork = null; itunesArtworkHash = null; }
        return itunesArtwork;
    }
}
