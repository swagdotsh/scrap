using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Scrap;

/// Reads the current track from iTunes for Windows through its COM scripting interface (iTunes.Application).
/// iTunes doesn't report to Windows' media controls, so this is the only way to see what it's playing.
/// It only connects while iTunes is already open, so it never launches iTunes, and it lets go right after
/// each read so iTunes doesn't warn that another app is using it when you quit.
public sealed class ITunesPlayer
{
    public sealed record Snapshot(string Title, string Artist, string Album, double? Duration, double Position, bool Playing, string TrackId, byte[]? Artwork);

    private Task<Snapshot?>? reading;
    private Snapshot? last;
    private string? artworkTrackId;
    private byte[]? artwork;

    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("iTunes");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    public async Task<Snapshot?> ReadAsync()
    {
        if (!IsRunning()) { last = null; reading = null; return null; }
        // A busy iTunes (a dialog open, a library update) can block COM calls, so reads happen off the UI thread and
        // a slow one just keeps the previous answer.
        reading ??= Task.Run(Read);
        try
        {
            var result = await reading.WaitAsync(TimeSpan.FromSeconds(2));
            reading = null;
            return last = result;
        }
        catch (TimeoutException) { return last; }
        catch (Exception) { reading = null; return last = null; }
    }

    private Snapshot? Read()
    {
        var type = Type.GetTypeFromProgID("iTunes.Application");
        if (type == null || !IsRunning()) return null;
        var objects = new List<object>();
        object? Hold(object? value) { if (value != null && Marshal.IsComObject(value)) objects.Add(value); return value; }
        try
        {
            var app = Hold(Activator.CreateInstance(type))!;
            if (Hold(Get(app, "CurrentTrack")) is not { } track) return null;
            var title = Get(track, "Name") as string ?? "";
            var artist = Get(track, "Artist") as string ?? "";
            var album = Get(track, "Album") as string ?? "";
            var duration = Convert.ToDouble(Get(track, "Duration") ?? 0);
            var position = Convert.ToDouble(Get(app, "PlayerPosition") ?? 0);
            // ITPlayerState: 0 stopped, 1 playing, 2 fast forward, 3 rewind.
            var playing = Convert.ToInt32(Get(app, "PlayerState") ?? 0) == 1;
            var id = string.Join(':', Get(track, "TrackDatabaseID"), title, artist, album);
            if (id != artworkTrackId)
            {
                artworkTrackId = id;
                artwork = ReadArtwork(track, Hold);
            }
            return new(title, artist, album, duration > 0 ? duration : null, Math.Max(0, position), playing, id, artwork);
        }
        finally
        {
            for (var i = objects.Count - 1; i >= 0; i--) try { Marshal.FinalReleaseComObject(objects[i]); } catch { }
        }
    }

    private static byte[]? ReadArtwork(object track, Func<object?, object?> hold)
    {
        var path = Path.Combine(Path.GetTempPath(), "scrap-itunes-artwork-" + Environment.ProcessId);
        try
        {
            if (hold(Get(track, "Artwork")) is not { } collection || Convert.ToInt32(Get(collection, "Count") ?? 0) < 1) return null;
            if (hold(Get(collection, "Item", 1)) is not { } item) return null;
            File.Delete(path);
            item.GetType().InvokeMember("SaveToFile", BindingFlags.InvokeMethod, null, item, [path]);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch { return null; }
        finally { try { File.Delete(path); } catch { } }
    }

    private static object? Get(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args);
}
