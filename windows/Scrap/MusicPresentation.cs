using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scrap;

public static class MusicPresentation
{
    public static Uri ArtistUrl(string artist) => new("https://www.last.fm/music/" + Uri.EscapeDataString(artist));
    public static Uri TrackUrl(string artist, string track) => new(ArtistUrl(artist).AbsoluteUri + "/_/" + Uri.EscapeDataString(track));
    public static Uri AlbumUrl(string artist, string album) => new(ArtistUrl(artist).AbsoluteUri + "/" + Uri.EscapeDataString(album));
    public static Uri UserUrl(string user) => new("https://www.last.fm/user/" + Uri.EscapeDataString(user));
    public static Uri TagUrl(string tag) => new("https://www.last.fm/tag/" + Uri.EscapeDataString(tag));
    public static Uri ChartUrl(string kind, JsonNode row)
    {
        var name = row["name"]?.ToString() ?? "";
        var artist = row["artist"]?["name"]?.ToString() ?? row["artist"]?["#text"]?.ToString() ?? "";
        return kind switch { "artists" => ArtistUrl(name), "albums" => AlbumUrl(artist, name), _ => TrackUrl(artist, name) };
    }
    public static long? Count(JsonNode? value) => long.TryParse(value?.ToString(), out var count) && count >= 0 ? count : null;

    /// Why last.fm ignored a scrobble, from scrobbles.scrobble.ignoredMessage (code 1: artist ignored, 2: track
    /// ignored, 3: too old, 4: too new, 5: daily limit reached).
    public static string? IgnoredReason(JsonNode? scrobble)
    {
        var row = scrobble is JsonArray rows ? rows.FirstOrDefault() : scrobble;
        if (row?["ignoredMessage"] is not JsonObject message) return null;
        var text = message["#text"]?.ToString().Trim() ?? "";
        if (text.Length > 0) return text;
        return Count(message["code"]) switch
        {
            1 => "artist ignored",
            2 => "track ignored",
            3 => "timestamp too old",
            4 => "timestamp too new",
            5 => "daily scrobble limit reached",
            _ => null
        };
    }
    public static string ListeningSummary(PlayingTrack track, long? artistCount, long? trackCount)
    {
        if (artistCount == null || trackCount == null) return "Listening history unavailable.";
        if (artistCount == 0) return $"You've never scrobbled {track.Artist} before.";
        if (trackCount == 0) return $"You've scrobbled {track.Artist} {artistCount:N0} times, but not this track.";
        return $"You've scrobbled {track.Artist} {artistCount:N0} times and {track.Title} {trackCount:N0} times.";
    }
    public static string Biography(string html) => WebUtility.HtmlDecode(Regex.Replace(
        Regex.Replace(html, "<a\\b[^>]*>.*?</a>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase), "<[^>]+>", "")).Trim();

    /// At most three values for the "Your scrobbles" chart's scale, starting at 0 and rounded to fit the busiest
    /// month: a peak of 500 gives 0 / 250 / 500, and 2,000 gives 0 / 1,000 / 2,000.
    public static long[] AxisTicks(long maximum)
    {
        if (maximum <= 0) return [0, 1];
        var half = maximum / 2.0;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(half)));
        var fraction = half / magnitude;
        var nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 2.5 ? 2.5 : fraction <= 5 ? 5 : 10;
        var step = Math.Max(1, (long)Math.Ceiling(nice * magnitude));
        return [0, step, step * 2];
    }

    /// A last.fm wiki or bio as plain text, without the "User-contributed text is available…" licence line.
    public static string PageDescription(JsonNode? wiki)
    {
        var html = wiki?["content"]?.ToString() is { Length: > 0 } content ? content : wiki?["summary"]?.ToString() ?? "";
        var text = Regex.Replace(Biography(Regex.Replace(html, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase)), @"\s*User-contributed text is available.*$", "", RegexOptions.Singleline);
        // Removing last.fm's "Read more on Last.fm" link leaves its sentence's full stop behind on its own.
        return Regex.Replace(Regex.Replace(text, @"[ \t]+", " "), @"\s+\.\s*$", ".").Trim();
    }

    /// Drops versions of an album that's already in the list: the same name with a bracketed tag like
    /// "[Explicit]" or "(Deluxe)", or the same name followed by credits that include the artist. Different titles
    /// like "Vol. 2" are kept.
    public static List<T> DistinctAlbums<T>(IEnumerable<T> albums, Func<T, string> name, string artist)
    {
        static string Base(string value) => Regex.Replace(value, @"\s*[\[(][^\])]*[\])]", "").Trim().ToLowerInvariant();
        var lowerArtist = artist.ToLowerInvariant();
        var kept = new List<string>();
        var result = new List<T>();
        foreach (var album in albums)
        {
            var title = Base(name(album));
            if (kept.Any(earlier => title == earlier || title.StartsWith(earlier + " ", StringComparison.Ordinal) && title[earlier.Length..].Contains(lowerArtist, StringComparison.Ordinal))) continue;
            kept.Add(title);
            result.Add(album);
        }
        return result;
    }

    public static string FriendActivity(JsonNode? track, DateTimeOffset now)
    {
        var title = track?["name"]?.ToString() ?? "";
        if (title.Length == 0) return "No recent listening available";
        var artistNode = track!["artist"];
        var artist = artistNode is JsonObject ? artistNode["#text"]?.ToString() ?? artistNode["name"]?.ToString() ?? "" : artistNode?.ToString() ?? "";
        var line = artist.Length > 0 ? $"{title} · {artist}" : title;
        if (track["@attr"]?["nowplaying"]?.ToString() == "true") return line + "\nNow playing";
        return Count(track["date"]?["uts"]) is { } uts ? line + "\n" + Relative(DateTimeOffset.FromUnixTimeSeconds(uts), now) : line;
    }

    public static string Relative(DateTimeOffset date, DateTimeOffset now)
    {
        var elapsed = now - date;
        static string Plural(long value, string unit) => $"{value} {unit}{(value == 1 ? "" : "s")} ago";
        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1)) return Plural((long)elapsed.TotalMinutes, "minute");
        if (elapsed < TimeSpan.FromDays(1)) return Plural((long)elapsed.TotalHours, "hour");
        if (elapsed < TimeSpan.FromDays(2)) return "yesterday";
        if (elapsed < TimeSpan.FromDays(7)) return Plural((long)elapsed.TotalDays, "day");
        if (elapsed < TimeSpan.FromDays(30)) return Plural((long)elapsed.TotalDays / 7, "week");
        if (elapsed < TimeSpan.FromDays(365)) return Plural((long)elapsed.TotalDays / 30, "month");
        return Plural((long)elapsed.TotalDays / 365, "year");
    }

    public static Uri? ImageUrl(JsonNode? images) => ImageUrls(images).FirstOrDefault();

    public static IEnumerable<Uri> ImageUrls(JsonNode? images)
    {
        if (images is not JsonArray rows) yield break;
        var seen = new HashSet<Uri>();
        foreach (var row in rows.Reverse())
            if (Uri.TryCreate(row?["#text"]?.ToString(), UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
                !uri.AbsolutePath.Contains("2a96cbd8b46e442fc41c2b86b821562f") && seen.Add(uri)) yield return uri;
    }

    /// The image of the artist whose name matches exactly (ignoring case and accents): the smallest one at least
    /// 320 px wide, or the largest there is.
    public static Uri? SpotifyArtistImageUrl(JsonNode? response, string name)
    {
        var artist = Rows(response?["artists"]?["items"]).FirstOrDefault(a =>
            string.Compare(a["name"]?.ToString(), name, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) == 0);
        if (artist == null) return null;
        var images = Rows(artist["images"])
            .Select(i => (Url: Uri.TryCreate(i["url"]?.ToString(), UriKind.Absolute, out var uri) && uri.Scheme == "https" ? uri : null,
                          Width: int.TryParse(i["width"]?.ToString(), out var width) ? width : 0))
            .Where(i => i.Url != null).OrderBy(i => i.Width).ToList();
        return (images.FirstOrDefault(i => i.Width >= 320).Url ?? images.LastOrDefault().Url);
    }

    private static IEnumerable<JsonNode> Rows(JsonNode? node) => node is JsonArray array ? array.OfType<JsonNode>() : node == null ? [] : [node];
}
