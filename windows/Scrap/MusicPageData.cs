using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Scrap;

public sealed record PageLink(string Name, Uri Url, Uri[] Images);
public sealed record AlbumTrack(int Rank, string Name, Uri Url, double? Duration);
public sealed record MonthlyCount(DateTime Start, long Count);

public sealed record MusicPageInfo
{
    public required string Name { get; init; }
    public string? Artist { get; init; }
    public Uri[] Images { get; init; } = [];
    public long? Listeners { get; init; }
    public long? Scrobbles { get; init; }
    public long? UserScrobbles { get; init; }
    public string Description { get; init; } = "";
    public List<PageLink> Tags { get; init; } = [];
    public PageLink? Album { get; init; }
    public List<AlbumTrack> Tracks { get; init; } = [];
}

/// Loads what an artist, album, track or tag page shows. Caches are shared by every page for the session.
public sealed class MusicPageData(Func<Dictionary<string, string>, Task<JsonNode>> request, Func<string?> username)
{
    public const int LibraryPageSize = 500, LibraryMaxPages = 6;
    private static readonly TimeSpan LibraryLifetime = TimeSpan.FromMinutes(15), CurrentMonthLifetime = TimeSpan.FromMinutes(10);
    private sealed class LibraryPages { public List<ChartEntry> Entries = []; public int Fetched; public int Total = 1; public DateTimeOffset Date = DateTimeOffset.UtcNow; }
    private static readonly ConcurrentDictionary<string, LibraryPages> library = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> libraryLocks = new();
    private static readonly ConcurrentDictionary<string, (Dictionary<string, long> Counts, DateTimeOffset Fetched)> months = new();

    public string? User => username();
    public Func<Dictionary<string, string>, Task<JsonNode>> RequestAsync => request;

    public async Task<MusicPageInfo> InfoAsync(MusicItem item)
    {
        var args = new Dictionary<string, string> { ["autocorrect"] = "1" };
        if (User is { } user) args["username"] = user;
        switch (item.Kind)
        {
            case MusicItemKind.Artist:
            {
                args["method"] = "artist.getInfo"; args["artist"] = item.Name;
                var row = (await request(args))["artist"] ?? throw NoPage();
                return new()
                {
                    Name = Text(row["name"]) is { Length: > 0 } name ? name : item.Name,
                    Listeners = MusicPresentation.Count(row["stats"]?["listeners"]),
                    Scrobbles = MusicPresentation.Count(row["stats"]?["playcount"]),
                    UserScrobbles = MusicPresentation.Count(row["stats"]?["userplaycount"]),
                    Description = MusicPresentation.PageDescription(row["bio"]),
                    Tags = Links(row["tags"]?["tag"], "tag", 8)
                };
            }
            case MusicItemKind.Album:
            {
                args["method"] = "album.getInfo"; args["artist"] = item.Artist; args["album"] = item.Name;
                var row = (await request(args))["album"] ?? throw NoPage();
                var albumArtist = row["artist"] is JsonObject artistRow ? Text(artistRow["name"]) : Text(row["artist"]);
                if (albumArtist.Length == 0) albumArtist = item.Artist;
                var tracks = new List<AlbumTrack>();
                foreach (var (track, index) in LastFmClient.Rows(row["tracks"]?["track"]).Select((t, i) => (t, i)))
                {
                    var title = Text(track["name"]);
                    if (title.Length == 0) continue;
                    var trackArtist = Text(track["artist"]?["name"]) is { Length: > 0 } a ? a : albumArtist;
                    var rank = (int)(MusicPresentation.Count(track["@attr"]?["rank"]) ?? index + 1);
                    var seconds = MusicPresentation.Count(track["duration"]) is > 0 and var d ? (double?)d : null;
                    tracks.Add(new(rank, title, MusicItem.ForTrack(trackArtist, title).Url, seconds));
                }
                return new()
                {
                    Name = Text(row["name"]) is { Length: > 0 } name ? name : item.Name, Artist = albumArtist,
                    Images = PreferredCovers.Prepend(MusicPresentation.ImageUrls(row["image"]), albumArtist, Text(row["name"]) is { Length: > 0 } albumName ? albumName : item.Name),
                    Listeners = MusicPresentation.Count(row["listeners"]), Scrobbles = MusicPresentation.Count(row["playcount"]),
                    UserScrobbles = MusicPresentation.Count(row["userplaycount"]),
                    Description = MusicPresentation.PageDescription(row["wiki"]),
                    Tags = Links(row["tags"]?["tag"], "tag", 8), Tracks = tracks
                };
            }
            case MusicItemKind.Track:
            {
                args["method"] = "track.getInfo"; args["artist"] = item.Artist; args["track"] = item.Name;
                var row = (await request(args))["track"] ?? throw NoPage();
                var trackArtist = Text(row["artist"]?["name"]) is { Length: > 0 } a ? a : item.Artist;
                PageLink? album = null;
                if (row["album"] is JsonObject albumRow && Text(albumRow["title"]) is { Length: > 0 } albumTitle)
                {
                    var albumArtist = Text(albumRow["artist"]) is { Length: > 0 } aa ? aa : trackArtist;
                    album = new(albumTitle, MusicItem.ForAlbum(albumArtist, albumTitle).Url, PreferredCovers.Prepend(MusicPresentation.ImageUrls(albumRow["image"]), albumArtist, albumTitle));
                }
                return new()
                {
                    Name = Text(row["name"]) is { Length: > 0 } name ? name : item.Name, Artist = trackArtist,
                    Images = album?.Images ?? [],
                    Listeners = MusicPresentation.Count(row["listeners"]), Scrobbles = MusicPresentation.Count(row["playcount"]),
                    UserScrobbles = MusicPresentation.Count(row["userplaycount"]),
                    Description = MusicPresentation.PageDescription(row["wiki"]),
                    Tags = Links(row["toptags"]?["tag"], "tag", 8), Album = album
                };
            }
            default:
            {
                var row = (await request(new() { ["method"] = "tag.getInfo", ["tag"] = item.Name }))["tag"] ?? throw NoPage();
                JsonNode? similar = null;
                try { similar = await request(new() { ["method"] = "tag.getSimilar", ["tag"] = item.Name }); } catch { }
                return new()
                {
                    Name = Text(row["name"]) is { Length: > 0 } name ? name : item.Name,
                    Listeners = MusicPresentation.Count(row["reach"]), Scrobbles = MusicPresentation.Count(row["total"]),
                    Description = MusicPresentation.PageDescription(row["wiki"]),
                    Tags = Links(similar?["similartags"]?["tag"], "tag", 12)
                };
            }
        }
    }

    private static InvalidOperationException NoPage() => new("last.fm doesn't have a page for this.");

    private static List<PageLink> Links(JsonNode? rows, string kind, int limit) =>
        LastFmClient.Rows(rows).Select(r => Text(r["name"])).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(limit)
            .Select(n => new PageLink(n, kind == "tag" ? MusicItem.ForTag(n).Url : MusicItem.ForArtist(n).Url, [])).ToList();

    private async Task<List<ChartEntry>> ChartAsync(Dictionary<string, string> args, string root, string row, string kind, int limit)
    {
        try { return ProfileCharts.Entries((await request(args))[root]?[row], kind, limit); }
        catch { return []; }
    }

    public Task<List<ChartEntry>> ArtistTopAsync(string kind, string artist, int limit) =>
        ChartAsync(new() { ["method"] = "artist.getTop" + Capitalized(kind), ["artist"] = artist, ["autocorrect"] = "1", ["limit"] = Number(limit) }, "top" + kind, kind[..^1], kind, limit);

    public Task<List<ChartEntry>> SimilarArtistsAsync(string artist, int limit = 20) =>
        ChartAsync(new() { ["method"] = "artist.getSimilar", ["artist"] = artist, ["autocorrect"] = "1", ["limit"] = Number(limit) }, "similarartists", "artist", "artists", limit);

    public Task<List<ChartEntry>> SimilarTracksAsync(string artist, string track, int limit = 20) =>
        ChartAsync(new() { ["method"] = "track.getSimilar", ["artist"] = artist, ["track"] = track, ["autocorrect"] = "1", ["limit"] = Number(limit) }, "similartracks", "track", "tracks", limit);

    public async Task<List<ChartEntry>> TagTopAsync(string kind, string tag, int limit)
    {
        try
        {
            var json = await request(new() { ["method"] = "tag.getTop" + Capitalized(kind), ["tag"] = tag, ["limit"] = Number(limit) });
            return ProfileCharts.Entries((json["top" + kind] ?? json[kind])?[kind[..^1]], kind, limit);
        }
        catch { return []; }
    }

    /// Your all-time top artists, albums or tracks, 500 at a time, cached for 15 minutes.
    public async Task<List<ChartEntry>> LibraryChartAsync(string kind, int pages)
    {
        if (User is not { } user) return [];
        var key = user.ToLowerInvariant() + "|" + kind;
        await LoadLibraryPagesAsync(key, user, kind, cache => cache.Fetched >= Math.Min(pages, cache.Total));
        return library.TryGetValue(key, out var loaded) ? loaded.Entries : [];
    }

    /// Your top albums or tracks by the given artists. last.fm has no endpoint for this, so scrap walks your all-time
    /// chart (up to 6 pages of 500) and stops once it has `limit` results or has found all `expectedPlays`.
    public async Task<List<ChartEntry>> LibraryTopAsync(string kind, IEnumerable<string> artists, long expectedPlays, int limit)
    {
        if (User is not { } user || kind == "artists") return [];
        var names = artists.Select(a => a.ToLowerInvariant()).ToHashSet();
        var key = user.ToLowerInvariant() + "|" + kind;
        List<ChartEntry> Found(LibraryPages cache) => cache.Entries.Where(e => names.Contains(e.Artist.ToLowerInvariant())).ToList();
        await LoadLibraryPagesAsync(key, user, kind, cache =>
        {
            var found = Found(cache);
            return found.Count >= limit || found.Sum(e => e.Count) >= expectedPlays || cache.Fetched >= cache.Total || cache.Fetched >= LibraryMaxPages;
        });
        return library.TryGetValue(key, out var loaded) ? Found(loaded).Take(limit).ToList() : [];
    }

    private async Task LoadLibraryPagesAsync(string key, string user, string kind, Func<LibraryPages, bool> enough)
    {
        var gate = libraryLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var cache = library.GetOrAdd(key, _ => new LibraryPages());
            if (DateTimeOffset.UtcNow - cache.Date > LibraryLifetime) library[key] = cache = new LibraryPages();
            while (!enough(cache) && cache.Fetched < Math.Min(cache.Total, LibraryMaxPages))
            {
                var page = cache.Fetched + 1;
                JsonNode json;
                try { json = await request(new() { ["method"] = "user.getTop" + Capitalized(kind), ["user"] = user, ["period"] = "overall", ["limit"] = Number(LibraryPageSize), ["page"] = Number(page) }); }
                catch { return; }
                var root = json["top" + kind];
                if (root == null) return;
                cache.Entries.AddRange(ProfileCharts.Entries(root[kind[..^1]], kind, LibraryPageSize));
                cache.Fetched = page;
                cache.Total = (int)(MusicPresentation.Count(root["@attr"]?["totalPages"]) ?? page);
            }
        }
        finally { gate.Release(); }
    }

    /// How often you scrobbled the item in each of the last 12 months (this month last). Tags count your plays of
    /// `artistKeys`. Months are cached for the session; the current month is refreshed after 10 minutes.
    public async Task<List<MonthlyCount>> MonthlyAsync(MusicItem item, string canonicalName, string? canonicalArtist, IReadOnlySet<string>? artistKeys = null)
    {
        if (User is not { } user) return [];
        var now = DateTime.Now;
        var thisMonth = new DateTime(now.Year, now.Month, 1);
        var starts = Enumerable.Range(0, 12).Select(i => thisMonth.AddMonths(i - 11)).ToList();
        var (method, root, row, keys) = item.Kind switch
        {
            MusicItemKind.Artist => ("user.getWeeklyArtistChart", "weeklyartistchart", "artist",
                new HashSet<string> { ListeningReport.ArtistKey(item.Name), ListeningReport.ArtistKey(canonicalName) }),
            MusicItemKind.Album => ("user.getWeeklyAlbumChart", "weeklyalbumchart", "album",
                new HashSet<string> { ListeningReport.AlbumKey(item.Artist, item.Name), ListeningReport.AlbumKey(canonicalArtist ?? item.Artist, canonicalName) }),
            MusicItemKind.Track => ("user.getWeeklyTrackChart", "weeklytrackchart", "track",
                new HashSet<string> { ListeningReport.TrackKey(item.Artist, item.Name), ListeningReport.TrackKey(canonicalArtist ?? item.Artist, canonicalName) }),
            _ => ("user.getWeeklyArtistChart", "weeklyartistchart", "artist", new HashSet<string>(artistKeys ?? new HashSet<string>()))
        };
        using var gate = new SemaphoreSlim(4, 4);
        var counts = await Task.WhenAll(starts.Select(async start =>
        {
            await gate.WaitAsync();
            try
            {
                var end = start.AddMonths(1) < now ? start.AddMonths(1) : now;
                var chart = await MonthChartAsync(method, root, row, user, start, end, start == thisMonth);
                return chart == null ? 0 : keys.Sum(k => chart.GetValueOrDefault(k));
            }
            finally { gate.Release(); }
        }));
        return starts.Select((s, i) => new MonthlyCount(s, counts[i])).ToList();
    }

    private async Task<Dictionary<string, long>?> MonthChartAsync(string method, string root, string row, string user, DateTime start, DateTime end, bool current)
    {
        var from = new DateTimeOffset(start).ToUnixTimeSeconds();
        var key = $"{user.ToLowerInvariant()}|{method}|{from}";
        if (months.TryGetValue(key, out var cached) && (!current || DateTimeOffset.UtcNow - cached.Fetched < CurrentMonthLifetime)) return cached.Counts;
        JsonNode json;
        try { json = await request(new() { ["method"] = method, ["user"] = user, ["from"] = Number(from), ["to"] = Number(new DateTimeOffset(end).ToUnixTimeSeconds()) }); }
        catch { return null; }
        var counts = new Dictionary<string, long>();
        foreach (var entry in LastFmClient.Rows(json[root]?[row]))
        {
            var name = Text(entry["name"]);
            if (name.Length == 0 || MusicPresentation.Count(entry["playcount"]) is not { } plays) continue;
            var artist = Text(entry["artist"]?["#text"]);
            var k = row switch { "artist" => ListeningReport.ArtistKey(name), "album" => ListeningReport.AlbumKey(artist, name), _ => ListeningReport.TrackKey(artist, name) };
            counts[k] = counts.GetValueOrDefault(k) + plays;
        }
        months[key] = (counts, DateTimeOffset.UtcNow);
        return counts;
    }

    private static string Text(JsonNode? node) => LastFmClient.Text(node);
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Capitalized(string kind) => char.ToUpperInvariant(kind[0]) + kind[1..];
}
