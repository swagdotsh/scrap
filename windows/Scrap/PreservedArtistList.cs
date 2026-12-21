using System.Net;
using System.Text.Json;

namespace Scrap;

/// Bands and duos with "&" or ", " in their names that should never be split into separate artists, like the Mac
/// app's list. The copy that ships with scrap is used until a newer one is downloaded from GitHub, which scrap checks
/// for about once a week. The downloaded copy is kept for offline use.
public static class PreservedArtistList
{
    public static readonly Uri RemoteUrl = new("https://raw.githubusercontent.com/swagdotsh/scrap/main/scrap/PreservedArtists.txt");
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromDays(7);
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrap");
    private static string LocalPath => Path.Combine(Folder, "PreservedArtists.txt");
    private static string StatePath => Path.Combine(Folder, "preserved-artist-list.json");
    private static string BundledPath => Path.Combine(AppContext.BaseDirectory, "PreservedArtists.txt");
    private static readonly object gate = new();
    private static string[]? names;

    public sealed record State(DateTimeOffset? CheckedAt = null, DateTimeOffset? UpdatedAt = null, string? ETag = null);

    public static event Action? Changed;

    public static string[] Names
    {
        get
        {
            lock (gate) return names ??= Parse(Read(LocalPath) ?? Read(BundledPath) ?? "");
        }
    }

    public static State Status
    {
        get
        {
            try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new() : new(); }
            catch { return new(); }
        }
    }

    /// One name per line; blank lines and lines starting with # are skipped, and repeats are dropped.
    public static string[] Parse(string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#') && seen.Add(line)).ToArray();
    }

    /// Downloads the list when it's been a week since the last check (or always, with `force`). Only downloads it
    /// again when it changed on GitHub. Returns whether the names changed.
    public static async Task<bool> RefreshIfNeededAsync(HttpClient http, bool force = false)
    {
        var state = Status;
        if (!force && state.CheckedAt is { } last && DateTimeOffset.UtcNow - last < RefreshInterval) return false;
        using var request = new HttpRequestMessage(HttpMethod.Get, RemoteUrl);
        if (File.Exists(LocalPath) && state.ETag is { Length: > 0 } etag) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request); }
        catch { return false; }
        using var _ = response;
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            Save(state with { CheckedAt = DateTimeOffset.UtcNow });
            return false;
        }
        if (response.StatusCode != HttpStatusCode.OK) return false;
        string text;
        try { text = await response.Content.ReadAsStringAsync(); } catch { return false; }
        var fetched = Parse(text);
        if (fetched.Length == 0) return false;
        Directory.CreateDirectory(Folder);
        File.WriteAllText(LocalPath + ".tmp", text);
        File.Move(LocalPath + ".tmp", LocalPath, true);
        var changed = !fetched.SequenceEqual(Names, StringComparer.Ordinal);
        Save(state with { CheckedAt = DateTimeOffset.UtcNow, ETag = response.Headers.ETag?.ToString(), UpdatedAt = changed ? DateTimeOffset.UtcNow : state.UpdatedAt });
        if (!changed) return false;
        lock (gate) names = fetched;
        Changed?.Invoke();
        return true;
    }

    private static void Save(State state)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
        }
        catch { }
    }

    private static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; } catch { return null; }
    }
}
