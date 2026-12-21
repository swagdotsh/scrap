using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scrap;

/// last.fm Pro members can pick a preferred cover for each album. album.getInfo always returns the default cover, but
/// the account's own lists (like user.getTopAlbums) carry the preferred one, so scrap reads the library once and uses
/// those covers everywhere. Accounts without Pro skip this.
public static class PreferredCovers
{
    public const int MaxPages = 10;
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrap", "Cache");
    /// The account whose covers are used; covers loaded for any other account are ignored.
    public static Func<string?> CurrentUser { get; set; } = () => null;

    private sealed record Store(DateTimeOffset Fetched, Dictionary<string, string> Covers);

    private static readonly object gate = new();
    private static string? user;
    private static Dictionary<string, Uri> covers = [];
    private static bool loading;

    public static string Key(string artist, string album) => album.ToLowerInvariant() + "\n" + artist.ToLowerInvariant();

    /// The current account's preferred cover for an album, if it's a Pro account that has one.
    public static Uri? Find(string? artist, string? album)
    {
        if (string.IsNullOrEmpty(artist) || string.IsNullOrEmpty(album) || CurrentUser()?.ToLowerInvariant() is not { } current) return null;
        lock (gate) return current == user && covers.TryGetValue(Key(artist, album), out var url) ? url : null;
    }

    /// `urls` with the preferred cover first, when there is one.
    public static Uri[] Prepend(IEnumerable<Uri> urls, string? artist, string? album)
    {
        var list = urls.ToList();
        if (Find(artist, album) is { } preferred) { list.Remove(preferred); list.Insert(0, preferred); }
        return [.. list];
    }

    public static async Task LoadAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string account, bool force = false)
    {
        var id = account.ToLowerInvariant();
        Store? stored;
        lock (gate)
        {
            if (loading) return;
            stored = Read(id);
            if (user != id)
            {
                user = id;
                covers = Parse(stored);
            }
            if (!force && stored != null && DateTimeOffset.UtcNow - stored.Fetched < RefreshInterval) return;
            loading = true;
        }
        try
        {
            var fresh = await FetchAsync(request, id);
            lock (gate)
            {
                if (user != id) return;
                covers = fresh;
            }
            Write(id, new Store(DateTimeOffset.UtcNow, fresh.ToDictionary(p => p.Key, p => p.Value.AbsoluteUri)));
        }
        catch { }
        finally { lock (gate) loading = false; }
    }

    private static async Task<Dictionary<string, Uri>> FetchAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string id)
    {
        var info = await request(new() { ["method"] = "user.getInfo", ["user"] = id });
        var result = new Dictionary<string, Uri>();
        if (MusicPresentation.Count(info["user"]?["subscriber"]) != 1) return result;
        var page = 1; var totalPages = 1;
        do
        {
            var json = await request(new()
            {
                ["method"] = "user.getTopAlbums", ["user"] = id, ["period"] = "overall", ["limit"] = "1000", ["page"] = page.ToString(CultureInfo.InvariantCulture)
            });
            var root = json["topalbums"];
            totalPages = (int)(MusicPresentation.Count(root?["@attr"]?["totalPages"]) ?? 1);
            foreach (var row in Rows(root?["album"]))
            {
                var album = row["name"]?.ToString() ?? "";
                var artist = row["artist"]?["name"]?.ToString() ?? "";
                if (album.Length > 0 && artist.Length > 0 && MusicPresentation.ImageUrl(row["image"]) is { } url) result[Key(artist, album)] = url;
            }
            page++;
        } while (page <= Math.Min(totalPages, MaxPages));
        return result;
    }

    private static Dictionary<string, Uri> Parse(Store? store) =>
        store?.Covers.Select(p => (p.Key, Url: Uri.TryCreate(p.Value, UriKind.Absolute, out var url) ? url : null))
            .Where(p => p.Url != null).ToDictionary(p => p.Key, p => p.Url!) ?? [];

    private static IEnumerable<JsonNode> Rows(JsonNode? node) => node is JsonArray array ? array.OfType<JsonNode>() : node == null ? [] : [node];

    private static string PathFor(string id) => Path.Combine(Folder, "PreferredCovers-" + Uri.EscapeDataString(id) + ".json");

    private static Store? Read(string id)
    {
        try { return File.Exists(PathFor(id)) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(PathFor(id))) : null; }
        catch { return null; }
    }

    private static void Write(string id, Store store)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PathFor(id) + ".tmp", JsonSerializer.Serialize(store));
            File.Move(PathFor(id) + ".tmp", PathFor(id), true);
        }
        catch { }
    }
}
