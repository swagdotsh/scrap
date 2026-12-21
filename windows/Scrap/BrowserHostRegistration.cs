using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Scrap;

/// Tells Chrome, Edge and Firefox where scrap's native messaging host is. scrap does this each time it opens, so the
/// registration follows the app when it's moved or updated. Everything is per user (HKCU); nothing needs admin rights.
public static class BrowserHostRegistration
{
    private static readonly string[] ChromiumKeys =
    [
        @"Software\Google\Chrome\NativeMessagingHosts\" + BrowserHost.Name,
        @"Software\Microsoft\Edge\NativeMessagingHosts\" + BrowserHost.Name
    ];
    private const string FirefoxKey = @"Software\Mozilla\NativeMessagingHosts\" + BrowserHost.Name;

    /// The folder with the extension to load in the browser.
    public static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "BrowserExtension");

    public static void Register()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Scrap.exe");
        Directory.CreateDirectory(BrowserPlaybackStore.Folder);
        var chromium = Path.Combine(BrowserPlaybackStore.Folder, "host-chromium.json");
        var firefox = Path.Combine(BrowserPlaybackStore.Folder, "host-firefox.json");
        WriteIfChanged(chromium, Manifest(exe, "allowed_origins", $"chrome-extension://{BrowserHost.ChromeExtensionId}/"));
        WriteIfChanged(firefox, Manifest(exe, "allowed_extensions", BrowserHost.FirefoxExtensionId));
        foreach (var key in ChromiumKeys) SetDefault(key, chromium);
        SetDefault(FirefoxKey, firefox);
    }

    private static string Manifest(string exe, string allowKey, string allowed) => new JsonObject
    {
        ["name"] = BrowserHost.Name,
        ["description"] = "scrap",
        ["path"] = exe,
        ["type"] = "stdio",
        [allowKey] = new JsonArray(allowed)
    }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    private static void WriteIfChanged(string path, string contents)
    {
        try { if (File.Exists(path) && File.ReadAllText(path) == contents) return; } catch { }
        File.WriteAllText(path, contents);
    }

    private static void SetDefault(string subKey, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        if (key.GetValue(null) as string != value) key.SetValue(null, value);
    }
}
