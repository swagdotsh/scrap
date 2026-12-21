namespace Scrap;

/// The connection line at the bottom of the window: its text, the colour of its light and a longer explanation.
public static class ConnectionState
{
    public static (string Text, string Color, string Help) Describe(bool connected, bool configured, string? user, bool online, bool? reachable)
    {
        if (!configured) return ("Not connected", "caution", "Setup needed: last.fm app credentials are missing.");
        if (!connected) return ("Not connected", "caution", "Not signed in to last.fm.");
        // Windows sometimes reports no internet while last.fm still answers, so a working last.fm wins.
        if (reachable == true) return ($"Connected as {user}", "success", "Online (signed in and able to communicate with last.fm)");
        if (!online) return ("No internet connection", "critical", "Offline (no internet connection)");
        if (reachable == false) return ("Connected, can't communicate with last.fm", "caution", "Connected to the internet, but unable to communicate with last.fm. Try again later.");
        return ($"Connected as {user}", "caution", "Checking the connection to last.fm…");
    }
}
