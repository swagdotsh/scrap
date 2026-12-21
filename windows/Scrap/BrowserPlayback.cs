using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scrap;

/// What scrap's browser extension reports for one site, like the Mac app's BrowserPlayback.
public sealed record BrowserPlayback(string Service, string Title, string Artist, string Album, double? Duration, double Position,
    bool IsPlaying, string? Id, string? Artwork, bool? IsMusic = null)
{
    private const int MaxText = 512;

    public PlaybackService? PlaybackService => PlaybackServices.FromBrowserKey(Service);
    public PlayingTrack Track => new(Title, Artist, Album, Duration);

    public Uri? ArtworkUrl => Uri.TryCreate(Artwork, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;

    /// Reads one entry of a "playback" message. Returns null for an unknown site or a track without a title or artist.
    public static BrowserPlayback? FromMessage(JsonNode? message)
    {
        if (message is not JsonObject row) return null;
        string Clean(string key)
        {
            var value = row[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text.Trim() : "";
            return value.Length > MaxText ? value[..MaxText] : value;
        }
        double? Seconds(string key) => row[key] is JsonValue v && v.TryGetValue<double>(out var number) && double.IsFinite(number) && number >= 0 ? number : null;
        bool? Flag(string key) => row[key] is JsonValue v && v.TryGetValue<bool>(out var flag) ? flag : null;
        var service = Clean("service");
        var title = Clean("title");
        var artist = Clean("artist");
        if (PlaybackServices.FromBrowserKey(service) == null || title.Length == 0 || artist.Length == 0) return null;
        var id = Clean("id");
        var artwork = Clean("artwork");
        return new(service, title, artist, Clean("album"), Seconds("duration") is > 0 and var duration ? duration : null,
            Seconds("position") ?? 0, Flag("isPlaying") ?? false, id.Length == 0 ? null : id, artwork.Length == 0 ? null : artwork, Flag("isMusic"));
    }
}

/// The browser extension's native messaging host writes what's playing here, and the app reads it every second.
/// Each host process (one per browser) has its own file, so Chrome and Firefox can both be open.
public static class BrowserPlaybackStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(8);
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrap", "Browser");
    private static string SettingsPath => Path.Combine(Folder, "settings.json");

    private sealed record Snapshot(DateTimeOffset UpdatedAt, List<BrowserPlayback> Playbacks);
    private sealed record Settings(bool Enabled);

    public static bool IsEnabled()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath))?.Enabled ?? true; }
        catch { return true; }
    }

    public static void SetEnabled(bool enabled) => Write(SettingsPath, new Settings(enabled));

    public static void Save(IReadOnlyList<BrowserPlayback> playbacks, string owner, DateTimeOffset? now = null) =>
        Write(Path.Combine(Folder, $"playback-{owner}.json"), new Snapshot(now ?? DateTimeOffset.UtcNow, [.. playbacks]));

    public static void Remove(string owner)
    {
        try { File.Delete(Path.Combine(Folder, $"playback-{owner}.json")); } catch { }
    }

    /// Everything reported in the last few seconds, by any browser. When two browsers report the same site, the one
    /// that's playing wins, then the newest.
    public static List<BrowserPlayback> Load(DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        var found = new List<(BrowserPlayback Playback, DateTimeOffset At)>();
        string[] files;
        try { files = Directory.GetFiles(Folder, "playback-*.json"); } catch { return []; }
        foreach (var file in files)
        {
            try
            {
                var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(file));
                if (snapshot == null) continue;
                var age = time - snapshot.UpdatedAt;
                if (age.Duration() >= Lifetime)
                {
                    if (age > TimeSpan.FromMinutes(5)) try { File.Delete(file); } catch { }
                    continue;
                }
                // The position was read when the snapshot was saved; move it on by the time since.
                foreach (var playback in snapshot.Playbacks)
                    found.Add((playback.IsPlaying && age > TimeSpan.Zero ? playback with { Position = playback.Position + age.TotalSeconds } : playback, snapshot.UpdatedAt));
            }
            catch { }
        }
        return found.GroupBy(p => p.Playback.Service)
            .Select(g => g.OrderByDescending(p => p.Playback.IsPlaying).ThenByDescending(p => p.At).First().Playback)
            .OrderBy(p => Array.IndexOf(PlaybackServices.Browser, p.PlaybackService ?? PlaybackService.AppleMusicWeb))
            .ToList();
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Folder);
        var temporary = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, path, true);
    }
}

/// Scrap.exe runs as the browser extension's native messaging host when Chrome, Edge or Firefox starts it
/// (see Program.cs). Messages are a 4-byte length followed by that many bytes of UTF-8 JSON, both ways.
public static class BrowserHost
{
    public const string Name = "com.swagrelated.scrap";
    public const string FirefoxExtensionId = "scrap@swagrelated.com";
    /// The ID Chrome and Edge give the unpacked extension, fixed by the "key" in its manifest.json.
    public const string ChromeExtensionId = "kcehcmdmkbafahmgocadinnekjomdmga";
    public const string OpenSettingsEvent = @"Local\scrap-open-browser-settings";
    private const int MaxMessage = 1024 * 1024;

    /// Chrome and Edge pass the extension's origin; Firefox passes the host manifest's path and the extension's ID.
    public static bool IsLaunch(string[] args) =>
        args.Any(a => a.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) || a == FirefoxExtensionId);

    public static void Run(Stream input, Stream output, Action openSettings, string? owner = null)
    {
        owner ??= Environment.ProcessId.ToString();
        var reported = false;
        try
        {
            while (Read(input) is { } message)
            {
                switch (message["type"]?.GetValueKind() == JsonValueKind.String ? message["type"]!.GetValue<string>() : "")
                {
                    case "playback":
                        var playbacks = (message["playbacks"] as JsonArray ?? []).Select(BrowserPlayback.FromMessage).OfType<BrowserPlayback>().ToList();
                        try { BrowserPlaybackStore.Save(playbacks, owner); reported = true; } catch { }
                        continue;
                    case "setEnabled":
                        if (message["enabled"] is JsonValue value && value.TryGetValue<bool>(out var enabled))
                            try { BrowserPlaybackStore.SetEnabled(enabled); } catch { }
                        break;
                    case "openSettings":
                        try { openSettings(); } catch { }
                        break;
                }
                Write(output, State());
            }
        }
        finally { if (reported) BrowserPlaybackStore.Remove(owner); }
    }

    public static JsonObject State()
    {
        var playbacks = new JsonArray();
        foreach (var p in BrowserPlaybackStore.Load())
            playbacks.Add(new JsonObject
            {
                ["service"] = p.Service, ["title"] = p.Title, ["artist"] = p.Artist, ["album"] = p.Album,
                ["isPlaying"] = p.IsPlaying, ["isMusic"] = p.IsMusic != false
            });
        return new JsonObject { ["enabled"] = BrowserPlaybackStore.IsEnabled(), ["playbacks"] = playbacks };
    }

    public static JsonObject? Read(Stream input)
    {
        Span<byte> header = stackalloc byte[4];
        if (!Fill(input, header)) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxMessage) return null;
        var body = new byte[length];
        if (!Fill(input, body)) return null;
        try { return JsonNode.Parse(body) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    public static void Write(Stream output, JsonNode message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        output.Write(header);
        output.Write(body);
        output.Flush();
    }

    private static bool Fill(Stream input, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = input.Read(buffer[read..]);
            if (count == 0) return false;
            read += count;
        }
        return true;
    }
}
