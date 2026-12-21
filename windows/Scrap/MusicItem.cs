namespace Scrap;

public enum MusicItemKind { Artist, Album, Track, Tag }

/// An artist, album, track or tag that has an in-app page. Every last.fm /music/… and /tag/… link opens one.
public sealed record MusicItem(MusicItemKind Kind, string Name, string Artist = "")
{
    public static MusicItem ForArtist(string name) => new(MusicItemKind.Artist, name, name);
    public static MusicItem ForAlbum(string artist, string name) => new(MusicItemKind.Album, name, artist);
    public static MusicItem ForTrack(string artist, string name) => new(MusicItemKind.Track, name, artist);
    public static MusicItem ForTag(string name) => new(MusicItemKind.Tag, name);

    public Uri Url => Kind switch
    {
        MusicItemKind.Artist => LastFmUrl("music", Name),
        MusicItemKind.Album => LastFmUrl("music", Artist, Name),
        MusicItemKind.Track => LastFmUrl("music", Artist, "_", Name),
        _ => LastFmUrl("tag", Name)
    };

    /// last.fm's own link style: spaces become "+", everything else is percent-encoded.
    private static Uri LastFmUrl(string section, params string[] parts) =>
        new("https://www.last.fm/" + section + "/" + string.Join('/', parts.Select(p => p == "_" ? p : Uri.EscapeDataString(p).Replace("%20", "+"))));

    /// The page for a last.fm link, or null for other links (like user profiles), which open in the browser.
    /// Handles both "+" and "%20" for spaces and links with a language prefix like /de/music/….
    public static MusicItem? FromUrl(Uri? url)
    {
        if (url == null || !url.IsAbsoluteUri || url.Scheme is not ("https" or "http")) return null;
        var host = url.Host.ToLowerInvariant();
        if (host != "last.fm" && !host.EndsWith(".last.fm", StringComparison.Ordinal)) return null;
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 1 && parts[0].Length == 2 && parts[1] is "music" or "tag") parts.RemoveAt(0);
        if (parts.Count < 2 || parts[0] is not ("music" or "tag")) return null;
        var names = parts.Skip(1).Where(p => !p.StartsWith('+')).Select(p => Uri.UnescapeDataString(p.Replace('+', ' '))).ToList();
        if (names.Count == 0 || names[0].Length == 0) return null;
        if (parts[0] == "tag") return names.Count == 1 ? ForTag(names[0]) : null;
        return names.Count switch
        {
            1 => ForArtist(names[0]),
            2 => names[1] == "_" ? ForArtist(names[0]) : ForAlbum(names[0], names[1]),
            _ => ForTrack(names[0], names[2])
        };
    }
}
