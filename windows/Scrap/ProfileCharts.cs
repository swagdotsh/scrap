using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Scrap;

public sealed record ChartPeriod(string Key, string Title)
{
    /// "24hour", "thisweek", "thismonth" and "thisyear" aren't last.fm periods; they're built from the weekly charts
    /// (see LoadAsync).
    public static ChartPeriod[] All =>
    [
        new("24hour", "Last 24 hours"), new("thisweek", "This week"), new("7day", "Last 7 days"), new("thismonth", "This month"),
        new("1month", "Last 30 days"), new("6month", "Last 6 months"),
        new("thisyear", DateTime.Now.Year.ToString(CultureInfo.InvariantCulture)), new("12month", "Last 365 days"), new("overall", "All time")
    ];
    public static ChartPeriod From(string? key) => All.FirstOrDefault(p => p.Key == key) ?? All[2];

    /// The start of a period last.fm's top charts don't have: exactly the last 24 hours, or the start of this
    /// week, month or year.
    public DateTimeOffset? CustomRangeStart(DateTimeOffset now) => Key switch
    {
        "24hour" => now.AddHours(-24),
        "thisweek" or "thismonth" or "thisyear" => PeriodPace.StartOf(Key, now.LocalDateTime) is { } start ? PeriodPace.Local(start) : null,
        _ => null
    };
}

public sealed record ChartEntry(string Name, string Artist, long Count, Uri Url, Uri[] Images);

public static class ProfileCharts
{
    public static readonly string[] Kinds = ["artists", "albums", "tracks"];
    private static readonly ConcurrentDictionary<string, (Uri[] Urls, string AlbumArtist, string Album)> trackArtwork = new();
    private static readonly ConcurrentDictionary<string, Uri[]> albumArtwork = new();
    private static readonly ConcurrentDictionary<string, (List<ChartEntry> Entries, DateTimeOffset Fetched)> rangeCharts = new();
    private static readonly TimeSpan RangeLifetime = TimeSpan.FromMinutes(5);

    public static string Title(string kind) => kind switch { "artists" => "Top artists", "albums" => "Top albums", _ => "Top tracks" };

    public static async Task<List<ChartEntry>> LoadAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string user, string kind, ChartPeriod period, int limit = 5)
    {
        List<ChartEntry> entries;
        if (period.CustomRangeStart(DateTimeOffset.Now) is { } start)
            entries = (await RangeChartAsync(request, user, kind, period, start)).Take(limit).ToList();
        else
        {
            var json = await request(new() { ["method"] = "user.getTop" + char.ToUpperInvariant(kind[0]) + kind[1..], ["user"] = user, ["period"] = period.Key, ["limit"] = limit.ToString(CultureInfo.InvariantCulture) });
            entries = Entries(json["top" + kind]?[kind[..^1]], kind, limit);
        }
        // Weekly charts have no artwork, and last.fm leaves out some covers, so look them up for the short lists.
        if (kind == "artists" || limit > 10) return entries;
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].Images.Length == 0)
                entries[i] = entries[i] with { Images = kind == "tracks" ? await TrackArtworkAsync(request, entries[i].Artist, entries[i].Name) : await AlbumArtworkAsync(request, entries[i].Artist, entries[i].Name) };
        return entries;
    }

    /// The chart rows of a last.fm response, without repeats.
    public static List<ChartEntry> Entries(JsonNode? rows, string kind, int limit = int.MaxValue, string countKey = "playcount")
    {
        var entries = new List<ChartEntry>();
        foreach (var row in Rows(rows))
        {
            if (entries.Count >= limit) break;
            var name = row["name"]?.ToString() ?? "";
            if (name.Length == 0) continue;
            var artist = row["artist"] is JsonObject artistRow ? artistRow["name"]?.ToString() ?? artistRow["#text"]?.ToString() ?? "" : row["artist"]?.ToString() ?? "";
            var url = MusicPresentation.ChartUrl(kind, row);
            if (entries.All(e => e.Url != url))
                entries.Add(new(name, artist, MusicPresentation.Count(row[countKey]) ?? 0, url, MusicPresentation.ImageUrls(row["image"]).ToArray()));
        }
        return entries;
    }

    private static async Task<List<ChartEntry>> RangeChartAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string user, string kind, ChartPeriod period, DateTimeOffset start)
    {
        var key = $"{user.ToLowerInvariant()}|{kind}|{period.Key}";
        if (rangeCharts.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.Fetched < RangeLifetime) return cached.Entries;
        var singular = kind[..^1];
        var json = await request(new()
        {
            ["method"] = "user.getWeekly" + char.ToUpperInvariant(singular[0]) + singular[1..] + "Chart", ["user"] = user,
            ["from"] = start.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ["to"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
        });
        var entries = Entries(json["weekly" + singular + "chart"]?[singular], kind).OrderByDescending(e => e.Count).ToList();
        rangeCharts[key] = (entries, DateTimeOffset.UtcNow);
        return entries;
    }

    /// How many different artists, albums or tracks you've scrobbled, from the total of your all-time chart.
    public static async Task<long?> LibraryCountAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string user, string kind)
    {
        try
        {
            var json = await request(new() { ["method"] = "user.getTop" + char.ToUpperInvariant(kind[0]) + kind[1..], ["user"] = user, ["period"] = "overall", ["limit"] = "1" });
            return MusicPresentation.Count(json["top" + kind]?["@attr"]?["total"]);
        }
        catch { return null; }
    }

    /// A track's album cover. The album is remembered too, so a last.fm Pro member's preferred cover for it comes first.
    public static async Task<Uri[]> TrackArtworkAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string artist, string track)
    {
        var key = artist.ToLowerInvariant() + "\n" + track.ToLowerInvariant();
        if (trackArtwork.TryGetValue(key, out var cached)) return PreferredCovers.Prepend(cached.Urls, cached.AlbumArtist, cached.Album);
        try
        {
            var json = await request(new() { ["method"] = "track.getInfo", ["artist"] = artist, ["track"] = track });
            var album = json["track"]?["album"];
            var albumArtist = album?["artist"]?.ToString() is { Length: > 0 } name ? name : artist;
            var entry = trackArtwork[key] = (MusicPresentation.ImageUrls(album?["image"]).ToArray(), albumArtist, album?["title"]?.ToString() ?? "");
            return PreferredCovers.Prepend(entry.Urls, entry.AlbumArtist, entry.Album);
        }
        catch { return []; }
    }

    public static async Task<Uri[]> AlbumArtworkAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string artist, string album)
    {
        if (album.Length == 0) return [];
        if (PreferredCovers.Find(artist, album) is { } preferred)
            return [preferred, .. albumArtwork.TryGetValue(artist.ToLowerInvariant() + "\n" + album.ToLowerInvariant(), out var known) ? known.Where(u => u != preferred) : []];
        var key = artist.ToLowerInvariant() + "\n" + album.ToLowerInvariant();
        if (albumArtwork.TryGetValue(key, out var cached)) return cached;
        try
        {
            var json = await request(new() { ["method"] = "album.getInfo", ["artist"] = artist, ["album"] = album });
            return albumArtwork[key] = MusicPresentation.ImageUrls(json["album"]?["image"]).ToArray();
        }
        catch { return []; }
    }

    private static IEnumerable<JsonNode> Rows(JsonNode? node) => node is JsonArray array ? array.OfType<JsonNode>() : node == null ? [] : [node];
}
