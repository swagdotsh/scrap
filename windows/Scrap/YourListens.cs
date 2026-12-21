using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scrap;

/// Matching rules for "Your listens": every scrobble that credits an artist, whether as the main artist, in a
/// collaboration ("A & B"), or as a feature ("Song (feat. B)"). The same rules as the Mac and iPhone apps.
public static class ListensMatching
{
    // "(feat. X)", "[with X]", or an unbracketed "feat. X" at the end. A bare "with" is left alone so titles like
    // "Dance with Me" don't credit "Me".
    private static readonly Regex FeaturePattern = new(@"(?:[(\[](?:feat\.?|ft\.?|featuring|with)|\s(?:feat\.?|ft\.?|featuring))\s+([^)\]]+)", RegexOptions.IgnoreCase);
    private static readonly Regex FeatureInArtist = new(@"\s(?:feat\.?|ft\.?|featuring)\s", RegexOptions.IgnoreCase);
    private static readonly Regex TrailingFeature = new(@"\s(?:feat\.?|ft\.?|featuring)\s.*$", RegexOptions.IgnoreCase);

    public static string Normalized(string name) => name.Trim().ToLowerInvariant();

    public static string NormalizedAlbum(string name)
    {
        var album = Normalized(name);
        foreach (var suffix in new[] { " - single", " - ep" })
            if (album.EndsWith(suffix, StringComparison.Ordinal)) return album[..^suffix.Length];
        return album;
    }

    /// Names an artist field or a featured list could be credited under: the whole string plus each name split on
    /// ", " and " & " (keeping your own names and the shared preserved list together).
    public static HashSet<string> Names(string list, IReadOnlyCollection<string> custom, bool splittingAnd = false)
    {
        var result = new HashSet<string> { Normalized(list) };
        var pieces = splittingAnd ? list.Split(" and ") : [list];
        foreach (var piece in pieces)
        {
            result.Add(Normalized(piece));
            foreach (var name in MetadataCleanup.CreditedArtists(piece, custom)) result.Add(Normalized(name));
        }
        result.Remove("");
        return result;
    }

    /// Everyone credited on a track: the artist field (also split on "feat.") and any artists featured in the title.
    public static HashSet<string> CreditedNames(string artist, string title, IReadOnlyCollection<string> custom)
    {
        var result = new HashSet<string>();
        var artistField = artist;
        if (FeatureInArtist.Match(artist) is { Success: true } match)
        {
            result.UnionWith(Names(artist[(match.Index + match.Length)..], custom, true));
            artistField = artist[..match.Index];
        }
        result.UnionWith(Names(artistField, custom));
        foreach (var featured in FeaturedLists(title)) result.UnionWith(Names(featured, custom, true));
        return result;
    }

    public static List<string> FeaturedLists(string title) =>
        FeaturePattern.Matches(title).Select(m => m.Groups[1].Value.Trim()).Where(v => v.Length > 0).ToList();

    public static string AlbumKey(string album, string artist) => NormalizedAlbum(album) + "|" + Normalized(artist);

    /// The title without its featured artists, so "One Dance (feat. Wizkid & Kyla)" from Apple Music and plain
    /// "One Dance" from Spotify count as the same song.
    public static string BaseTitle(string title)
    {
        var baseTitle = MetadataCleanup.RemovingFeaturedArtists(title);
        if (TrailingFeature.Match(baseTitle) is { Success: true, Index: > 0 } match) baseTitle = baseTitle[..match.Index];
        return Normalized(baseTitle);
    }

    public static string TrackKey(string title, string artist) => BaseTitle(title) + "|" + Normalized(artist);

    /// Main artists in an artist field, leaving out anyone after "feat.".
    public static HashSet<string> MainArtists(string artist, IReadOnlyCollection<string> custom)
    {
        var field = FeatureInArtist.Match(artist) is { Success: true } match ? artist[..match.Index] : artist;
        return Names(field, custom);
    }
}

/// Plays per credited artist, album and song, from a scan of the whole last.fm library.
public sealed class ListensIndex
{
    public DateTimeOffset ScannedAt { get; set; }
    public Dictionary<string, long> Artists { get; set; } = [];
    public Dictionary<string, long> Albums { get; set; } = [];
    /// Missing in scans from before song pages were supported; those need a rescan.
    public Dictionary<string, long>? Tracks { get; set; }

    public void AddTrack(string artist, string title, long plays, IReadOnlyCollection<string> custom)
    {
        foreach (var name in ListensMatching.CreditedNames(artist, title, custom)) Artists[name] = Artists.GetValueOrDefault(name) + plays;
        Tracks ??= [];
        foreach (var name in ListensMatching.MainArtists(artist, custom))
        {
            var key = ListensMatching.TrackKey(title, name);
            Tracks[key] = Tracks.GetValueOrDefault(key) + plays;
        }
    }

    public void AddAlbum(string artist, string album, long plays, IReadOnlyCollection<string> custom)
    {
        foreach (var name in ListensMatching.CreditedNames(artist, "", custom))
        {
            var key = ListensMatching.AlbumKey(album, name);
            Albums[key] = Albums.GetValueOrDefault(key) + plays;
        }
    }

    public long ForArtist(string artist) => Artists.GetValueOrDefault(ListensMatching.Normalized(artist));

    public long? ForTrack(string title, string artist, IReadOnlyCollection<string> custom) =>
        Tracks?.GetValueOrDefault(ListensMatching.TrackKey(title, MetadataCleanup.PrimaryArtist(artist, custom)));

    public long ForAlbum(string album, string artist, IReadOnlyCollection<string> custom) =>
        Albums.GetValueOrDefault(ListensMatching.AlbumKey(album, MetadataCleanup.PrimaryArtist(artist, custom)));
}

/// Scans the library for "Your listens" and keeps one index per account in %LOCALAPPDATA%\Scrap\YourListens.
public sealed class YourListens
{
    public static readonly TimeSpan ReminderInterval = TimeSpan.FromDays(14);
    public static YourListens Shared { get; } = new();
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrap", "YourListens");

    public enum BannerKind { Scanning, Done, Failed }
    public sealed record Banner(BannerKind Kind, double Progress = 0);

    private readonly Dictionary<string, ListensIndex?> indexes = [];
    /// Your own names to keep intact (Settings > General), used with the shared preserved list.
    public Func<IReadOnlyCollection<string>> CustomNames { get; set; } = () => [];
    public bool IsScanning { get; private set; }
    /// Called on the thread that started the scan whenever the banner or an index changes.
    public event Action<Banner?>? Changed;

    public ListensIndex? Index(string? username)
    {
        if (username == null) return null;
        var id = username.ToLowerInvariant();
        if (indexes.TryGetValue(id, out var known)) return known;
        ListensIndex? index = null;
        try { if (File.Exists(PathFor(id))) index = JsonSerializer.Deserialize<ListensIndex>(File.ReadAllText(PathFor(id))); } catch { }
        return indexes[id] = index;
    }

    public async Task ScanAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string username)
    {
        if (IsScanning) return;
        IsScanning = true;
        Changed?.Invoke(new Banner(BannerKind.Scanning));
        Banner result;
        try
        {
            var index = await BuildIndexAsync(request, username, CustomNames(), progress => Changed?.Invoke(new Banner(BannerKind.Scanning, progress)));
            var id = username.ToLowerInvariant();
            Directory.CreateDirectory(Folder);
            await File.WriteAllTextAsync(PathFor(id) + ".tmp", JsonSerializer.Serialize(index));
            File.Move(PathFor(id) + ".tmp", PathFor(id), true);
            indexes[id] = index;
            result = new Banner(BannerKind.Done);
        }
        catch { result = new Banner(BannerKind.Failed); }
        finally { IsScanning = false; }
        Changed?.Invoke(result);
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Changed?.Invoke(null);
    }

    public static async Task<ListensIndex> BuildIndexAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string username, IReadOnlyCollection<string> custom, Action<double> progress)
    {
        var index = new ListensIndex { ScannedAt = DateTimeOffset.UtcNow };
        var sources = new[] { (Method: "user.getTopTracks", Root: "toptracks", Key: "track"), (Method: "user.getTopAlbums", Root: "topalbums", Key: "album") };
        var totals = new[] { 1, 1 };
        var done = new[] { 0, 0 };
        for (var position = 0; position < sources.Length; position++)
        {
            var source = sources[position];
            var page = 1;
            do
            {
                var json = await FetchAsync(request, new()
                {
                    ["method"] = source.Method, ["user"] = username, ["period"] = "overall", ["limit"] = "1000", ["page"] = page.ToString(CultureInfo.InvariantCulture)
                });
                var root = json[source.Root] ?? throw new InvalidOperationException("last.fm sent no library.");
                totals[position] = (int)Math.Max(1, MusicPresentation.Count(root["@attr"]?["totalPages"]) ?? 1);
                foreach (var row in Rows(root[source.Key]))
                {
                    var name = row["name"]?.ToString() ?? "";
                    var artist = row["artist"]?["name"]?.ToString() ?? "";
                    if (name.Length == 0 || artist.Length == 0 || MusicPresentation.Count(row["playcount"]) is not { } plays || plays <= 0) continue;
                    if (position == 0) index.AddTrack(artist, name, plays, custom);
                    else index.AddAlbum(artist, name, plays, custom);
                }
                done[position] = page;
                // Albums are usually far fewer pages than tracks, so the bar is weighted by tracks.
                progress(Math.Min(0.99, (double)done[0] / totals[0] * 0.8 + (double)done[1] / totals[1] * 0.2));
                page++;
            } while (page <= totals[position]);
        }
        index.Tracks ??= [];
        index.ScannedAt = DateTimeOffset.UtcNow;
        return index;
    }

    private static async Task<JsonNode> FetchAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, Dictionary<string, string> args)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await request(args); }
            catch when (attempt < 4) { await Task.Delay(TimeSpan.FromSeconds(attempt * 2)); }
        }
    }

    private static string PathFor(string id) => Path.Combine(Folder, Uri.EscapeDataString(id) + ".json");
    private static IEnumerable<JsonNode> Rows(JsonNode? node) => node is JsonArray array ? array.OfType<JsonNode>() : node == null ? [] : [node];
}
