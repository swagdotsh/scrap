using System.Diagnostics;

namespace Scrap;

public static class Program
{
    /// Scrap.exe is also the browser extension's native messaging host. A browser starts it with the extension's
    /// origin or ID, and then it only relays messages: no window, tray icon or scrobbling.
    [STAThread]
    public static void Main(string[] args)
    {
        if (BrowserHost.IsLaunch(args))
        {
            BrowserHost.Run(Console.OpenStandardInput(), Console.OpenStandardOutput(), OpenBrowserSettings);
            return;
        }
        XamlGeneratedProgram.XamlGeneratedMain();
    }

    /// Shows Settings → Browser Scrobbling in the running app, or opens scrap there.
    private static void OpenBrowserSettings()
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(BrowserHost.OpenSettingsEvent);
            signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            if (Environment.ProcessPath is { } exe) Process.Start(new ProcessStartInfo(exe, "--page browser") { UseShellExecute = false });
        }
    }
}
