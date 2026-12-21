using System.Security.Cryptography;
using System.Text;

namespace Scrap;

/// Artist images saved on this PC, with a marker for artists Spotify has no image for. Both expire after 24 hours.
public sealed class ArtistImageDiskCache(string folder)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    public abstract record Lookup
    {
        public sealed record Found(byte[] Image, DateTimeOffset Expires) : Lookup;
        public sealed record NoImage(DateTimeOffset Expires) : Lookup;
    }

    private bool pruned;

    public Lookup? Read(string key, DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        Prune(time);
        try
        {
            if (Saved(File(key, "image"), time) is { } saved)
            {
                var data = System.IO.File.ReadAllBytes(File(key, "image"));
                if (data.Length > 0) return new Lookup.Found(data, saved + Lifetime);
            }
            if (Saved(File(key, "none"), time) is { } none) return new Lookup.NoImage(none + Lifetime);
        }
        catch { }
        return null;
    }

    public void Store(string key, byte[]? image)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var (kept, replaced) = image == null ? ("none", "image") : ("image", "none");
            System.IO.File.Delete(File(key, replaced));
            var path = File(key, kept);
            System.IO.File.WriteAllBytes(path + ".tmp", image ?? []);
            System.IO.File.Move(path + ".tmp", path, true);
        }
        catch { }
    }

    private DateTimeOffset? Saved(string path, DateTimeOffset now)
    {
        if (!System.IO.File.Exists(path)) return null;
        var saved = new DateTimeOffset(System.IO.File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        var age = now - saved;
        if (age >= TimeSpan.FromMinutes(-1) && age < Lifetime) return saved;
        try { System.IO.File.Delete(path); } catch { }
        return null;
    }

    private void Prune(DateTimeOffset now)
    {
        if (pruned) return;
        pruned = true;
        try { foreach (var path in Directory.GetFiles(folder)) Saved(path, now); } catch { }
    }

    private string File(string key, string kind) =>
        Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant() + "." + kind);
}
