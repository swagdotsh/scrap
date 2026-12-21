using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Scrap;

/// Artist images from Spotify's Web API, saved on this PC for up to 24 hours. Without Spotify credentials in
/// .env, artists show a placeholder.
public sealed class ArtistImages : IDisposable
{
    public static TimeSpan Lifetime => ArtistImageDiskCache.Lifetime;
    private sealed record Entry(byte[]? Image, DateTimeOffset Expires);
    private readonly Dictionary<string, Entry> memory = [];
    private readonly Dictionary<string, Task<byte[]?>> pending = [];
    private readonly ArtistImageDiskCache disk;
    private readonly SpotifyArtistSearch spotify;

    public ArtistImages(AppConfiguration configuration, string? folder = null)
    {
        disk = new ArtistImageDiskCache(folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrap", "ArtistImages"));
        spotify = new SpotifyArtistSearch(configuration.SpotifyClientId, configuration.SpotifyClientSecret);
    }

    public bool Configured => spotify.Configured;

    /// Splits a credit like "Drake, Future & Molly Santana" into its artists (set by the main window, which knows
    /// your preserved artist names).
    public Func<string, IReadOnlyList<string>> Credits { get; set; } = name => MetadataCleanup.CreditedArtists(name);
    private readonly Dictionary<string, byte[]?> collages = [];

    /// The artist's photo, or for a collaboration a collage of each credited artist's photo, in credit order.
    /// Artists without a photo are skipped; when none has one, the combined credit is looked up as one name.
    public async Task<byte[]?> PhotoAsync(string name, Func<bool>? active = null)
    {
        var credited = Credits(name.Trim());
        if (credited.Count <= 1) return await PortraitAsync(name, active);
        var key = string.Join('\n', credited.Take(ArtistCollage.MaxArtists)).ToLowerInvariant();
        if (collages.TryGetValue(key, out var cached)) return cached;
        var photos = await Task.WhenAll(credited.Take(ArtistCollage.MaxArtists).Select(artist => PortraitAsync(artist, active)));
        var found = photos.OfType<byte[]>().ToList();
        if (found.Count == 0) return await PortraitAsync(name, active);
        if (found.Count == 1) return found[0];
        var collage = await ComposeAsync(found, 512);
        // Only remember a complete collage; a lookup that gave up early is retried next time.
        if (collage != null && photos.All(p => p != null)) collages[key] = collage;
        return collage ?? found[0];
    }

    /// Draws the photos into one square PNG: each photo is cropped to fill its tile, with a thin transparent gap.
    private static async Task<byte[]?> ComposeAsync(IReadOnlyList<byte[]> photos, int size)
    {
        try
        {
            var gap = ArtistCollage.Gap(size);
            var canvas = new byte[size * size * 4];
            var columns = ArtistCollage.Columns(photos);
            var widths = ArtistCollage.Lengths(size, columns.Count, gap);
            var x = 0;
            for (var c = 0; c < columns.Count; c++)
            {
                var heights = ArtistCollage.Lengths(size, columns[c].Count, gap);
                var y = 0;
                for (var r = 0; r < columns[c].Count; r++)
                {
                    await DrawTileAsync(columns[c][r], canvas, size, x, y, widths[c], heights[r]);
                    y += heights[r] + gap;
                }
                x += widths[c] + gap;
            }
            using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)size, (uint)size, 96, 96, canvas);
            await encoder.FlushAsync();
            var bytes = new byte[output.Size];
            using var reader = new Windows.Storage.Streams.DataReader(output.GetInputStreamAt(0));
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch { return null; }
    }

    private static async Task DrawTileAsync(byte[] photo, byte[] canvas, int size, int left, int top, int width, int height)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(photo);
            await writer.StoreAsync();
        }
        stream.Seek(0);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var scale = Math.Max((double)width / decoder.OrientedPixelWidth, (double)height / decoder.OrientedPixelHeight);
        var scaledWidth = (uint)Math.Max(width, Math.Ceiling(decoder.OrientedPixelWidth * scale));
        var scaledHeight = (uint)Math.Max(height, Math.Ceiling(decoder.OrientedPixelHeight * scale));
        var transform = new Windows.Graphics.Imaging.BitmapTransform
        {
            ScaledWidth = scaledWidth, ScaledHeight = scaledHeight, InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant,
            Bounds = new Windows.Graphics.Imaging.BitmapBounds { X = (scaledWidth - (uint)width) / 2, Y = (scaledHeight - (uint)height) / 2, Width = (uint)width, Height = (uint)height }
        };
        var pixels = (await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, transform,
            Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
        for (var row = 0; row < height; row++)
            Buffer.BlockCopy(pixels, row * width * 4, canvas, ((top + row) * size + left) * 4, width * 4);
    }

    /// Call from the UI thread; lookups for the same artist share one request. `active` lets a lookup that's
    /// waiting its turn give up once its view is gone.
    public Task<byte[]?> PortraitAsync(string name, Func<bool>? active = null)
    {
        name = name.Trim();
        var key = name.ToLowerInvariant();
        if (key.Length == 0) return Task.FromResult<byte[]?>(null);
        if (memory.TryGetValue(key, out var entry) && entry.Expires > DateTimeOffset.UtcNow) return Task.FromResult(entry.Image);
        if (pending.TryGetValue(key, out var running)) return running;
        var task = LoadAsync(name, key, active);
        if (!task.IsCompleted) pending[key] = task;
        return task;
    }

    private async Task<byte[]?> LoadAsync(string name, string key, Func<bool>? active)
    {
        try
        {
            switch (disk.Read(key))
            {
                case ArtistImageDiskCache.Lookup.Found found:
                    memory[key] = new(found.Image, found.Expires);
                    return found.Image;
                case ArtistImageDiskCache.Lookup.NoImage none:
                    memory[key] = new(null, none.Expires);
                    return null;
            }
            if (active?.Invoke() == false) return null;
            var result = await spotify.ImageAsync(name, active);
            switch (result)
            {
                case SpotifyArtistSearch.Result.Found found:
                    disk.Store(key, found.Image);
                    memory[key] = new(found.Image, DateTimeOffset.UtcNow + Lifetime);
                    return found.Image;
                case SpotifyArtistSearch.Result.NoImage:
                    disk.Store(key, null);
                    memory[key] = new(null, DateTimeOffset.UtcNow + Lifetime);
                    return null;
                default:
                    memory[key] = new(null, DateTimeOffset.UtcNow.AddMinutes(5));
                    return null;
            }
        }
        finally { pending.Remove(key); }
    }

    public void Dispose() => spotify.Dispose();
}

/// Searches Spotify for an artist with an app-only (client credentials) token. Requests are spaced a second
/// apart, and a rate limit pauses lookups until Spotify says to try again, even across restarts.
public sealed class SpotifyArtistSearch(string clientId, string clientSecret) : IDisposable
{
    public abstract record Result
    {
        public sealed record Found(byte[] Image) : Result;
        public sealed record NoImage : Result;
        public sealed record Unavailable : Result;
    }

    private const string PausedUntilFile = "spotify-search-paused-until.json";
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly SemaphoreSlim turn = new(1, 1);
    private (string Value, DateTimeOffset Expires)? token;
    private DateTimeOffset nextRequest = LoadPausedUntil();

    public bool Configured => clientId.Length > 0 && clientSecret.Length > 0;
    private bool Paused => nextRequest - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1);

    private static DateTimeOffset LoadPausedUntil()
    {
        try { return LocalStore.Load(PausedUntilFile, DateTimeOffset.MinValue); } catch { return DateTimeOffset.MinValue; }
    }

    public async Task<Result> ImageAsync(string name, Func<bool>? active = null)
    {
        if (!Configured || Paused) return new Result.Unavailable();
        try
        {
            var lookup = await ImageUrlAsync(name, active);
            if (lookup is HttpStatusCode.Unauthorized) { token = null; lookup = await ImageUrlAsync(name, active); }
            if (lookup is not Uri url) return lookup is false ? new Result.NoImage() : new Result.Unavailable();
            using var response = await http.GetAsync(url);
            var data = response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync() : [];
            return data.Length > 0 ? new Result.Found(data) : new Result.Unavailable();
        }
        catch { return new Result.Unavailable(); }
    }

    /// A Uri when the artist has an image, false when it has none, or a status code or null when the search failed.
    private async Task<object?> ImageUrlAsync(string name, Func<bool>? active)
    {
        if (await AccessTokenAsync() is not { } accessToken) return null;
        if (!await WaitForTurnAsync() || active?.Invoke() == false) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.spotify.com/v1/search?type=artist&limit=10&q=" + Uri.EscapeDataString(name));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Unauthorized) return HttpStatusCode.Unauthorized;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
            wait = TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 1, ArtistImages.Lifetime.TotalSeconds));
            var until = DateTimeOffset.UtcNow + wait;
            if (until > nextRequest) nextRequest = until;
            try { LocalStore.Save(PausedUntilFile, nextRequest); } catch { }
            return response.StatusCode;
        }
        if (!response.IsSuccessStatusCode) return response.StatusCode;
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        return MusicPresentation.SpotifyArtistImageUrl(json, name) is { } url ? url : false;
    }

    private async Task<bool> WaitForTurnAsync()
    {
        await turn.WaitAsync();
        try
        {
            if (Paused) return false;
            var delay = nextRequest - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            nextRequest = DateTimeOffset.UtcNow.AddSeconds(1);
            return true;
        }
        finally { turn.Release(); }
    }

    private async Task<string?> AccessTokenAsync()
    {
        if (token is { } saved && saved.Expires > DateTimeOffset.UtcNow) return saved.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + clientSecret)));
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode) return null;
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        var value = json?["access_token"]?.ToString();
        if (string.IsNullOrEmpty(value)) return null;
        var lifetime = int.TryParse(json?["expires_in"]?.ToString(), out var seconds) ? seconds : 3600;
        token = (value, DateTimeOffset.UtcNow.AddSeconds(Math.Max(lifetime - 60, 60)));
        return value;
    }

    public void Dispose() => http.Dispose();
}
