namespace Scrap;

public sealed record MetadataCleanup(bool FirstArtistOnly = false, bool RemoveAlbumSuffixes = false, string[]? PreservedArtists = null, bool RemoveAppleMusicEdition = false, bool RemoveFeaturedArtists = false)
{
    public static MetadataCleanup Defaults => new(false, false, ["Earth, Wind & Fire"]);
    public string[] ArtistsToPreserve => (PreservedArtists ?? ["Earth, Wind & Fire"])
        .Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public PlayingTrack Apply(PlayingTrack track, string source)
    {
        var artist = FirstArtistOnly ? PrimaryArtist(track.Artist, ArtistsToPreserve) : track.Artist;
        var album = track.Album;
        if (RemoveAlbumSuffixes)
        {
            const string editionSuffix = " (Apple Music Edition)";
            if (RemoveAppleMusicEdition && album.EndsWith(editionSuffix, StringComparison.Ordinal))
                album = album[..^editionSuffix.Length];
            album = System.Text.RegularExpressions.Regex.Replace(album,
                @"\s*(?:[-–—:]\s*(?:single|ep|deluxe(?: edition)?|expanded edition|bonus tracks?|remaster(?:ed)?(?: \d{4})?|anniversary edition|commentary|soundtrack)|\s*\((?:deluxe(?: edition)?|expanded edition|bonus tracks?|remaster(?:ed)?(?: \d{4})?|\d{4} remaster|anniversary edition|soundtrack)[^)]*\))\s*$",
                "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }
        var title = RemoveFeaturedArtists ? RemovingFeaturedArtists(track.Title) : track.Title;
        return track with { Title = title, Artist = artist, Album = album, OriginalTitle = track.Title, OriginalArtist = track.Artist, OriginalAlbum = track.Album };
    }

    /// What separates artists in a credit like "Drake, Future & Molly Santana".
    private static readonly string[] Separators = [" & ", ", ", " feat. ", " feat ", " ft. ", " ft ", " / ", " x "];

    /// The first artist of a credit. Names on your own list or the shared preserved list (like "Earth, Wind & Fire")
    /// are kept whole; when several match, the longest wins.
    public static string PrimaryArtist(string artist, IEnumerable<string>? custom = null, IEnumerable<string>? shared = null)
    {
        var keep = -1;
        foreach (var name in (custom ?? []).Concat(shared ?? PreservedArtistList.Names))
        {
            if (name.Length <= keep || !artist.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = artist[name.Length..];
            if (rest.Length == 0 || Separators.Any(s => rest.StartsWith(s, StringComparison.OrdinalIgnoreCase))) keep = name.Length;
        }
        if (keep > 0) return artist[..keep];
        var boundary = Separators.Select(s => artist.IndexOf(s, StringComparison.OrdinalIgnoreCase)).Where(i => i > 0).DefaultIfEmpty(-1).Min();
        return boundary > 0 ? artist[..boundary].Trim() : artist;
    }

    /// Every artist in a credit, in order, using the same rules as PrimaryArtist.
    public static List<string> CreditedArtists(string artist, IEnumerable<string>? custom = null, IEnumerable<string>? shared = null)
    {
        var customNames = (custom ?? []).ToArray();
        var sharedNames = (shared ?? PreservedArtistList.Names).ToArray();
        var names = new List<string>();
        var remaining = artist.Trim();
        while (remaining.Length > 0)
        {
            var first = PrimaryArtist(remaining, customNames, sharedNames);
            var consumed = remaining.IndexOf(first, StringComparison.Ordinal) + first.Length;
            remaining = remaining[Math.Max(first.Length, consumed)..];
            if (Separators.FirstOrDefault(s => remaining.StartsWith(s, StringComparison.OrdinalIgnoreCase)) is { } separator)
                remaining = remaining[separator.Length..];
            remaining = remaining.TrimStart();
            var name = first.Trim();
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        }
        return names;
    }

    /// The first credited artist of a collaboration, or null when the credit is a single artist.
    public static string? LeadArtist(string artist, IEnumerable<string>? custom = null, IEnumerable<string>? shared = null)
    {
        var credited = CreditedArtists(artist, custom, shared);
        return credited.Count > 1 && !string.Equals(credited[0], artist, StringComparison.OrdinalIgnoreCase) ? credited[0] : null;
    }

    public static string RemovingFeaturedArtists(string title)
    {
        var cleaned = System.Text.RegularExpressions.Regex.Replace(title, @"\s*[(\[](?:feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        return cleaned.Length == 0 ? title : cleaned;
    }

    public static string PreviewArtist(string artist, MetadataCleanup settings) => settings.Apply(new PlayingTrack("", artist, "", null), "AppleMusic").Artist;
    public static string PreviewAlbum(string album, MetadataCleanup settings) => settings.Apply(new PlayingTrack("", "", album, null), "AppleMusic").Album;
    public static string PreviewTitle(string title, MetadataCleanup settings) => settings.Apply(new PlayingTrack(title, "", "", null), "AppleMusic").Title;
}
