namespace Scrap;

/// DiscordApplicationId is optional. It's needed for Discord Rich Presence, and its name is shown as "Listening to …" on Discord.
/// The per-service Discord IDs are optional too; a service without its own ID uses DiscordApplicationId.
/// The Spotify client ID and secret are optional. They're only used to look up artist images.
public sealed record AppConfiguration(string ApiKey, string SharedSecret, string DiscordApplicationId = "", string SpotifyClientId = "", string SpotifyClientSecret = "",
    string DiscordSpotifyApplicationId = "", string DiscordSoundCloudApplicationId = "", string DiscordYouTubeMusicApplicationId = "",
    string DiscordUntitledApplicationId = "")
{
    /// Reads the keys built into the app from the repo's .env (see EmbedScrapKeys in Scrap.csproj). Missing keys come back empty.
    public static AppConfiguration Load()
    {
        using var stream = typeof(AppConfiguration).Assembly.GetManifestResourceStream("Scrap.Keys");
        if (stream is null) return Parse("");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Parse(Decode(bytes));
    }

    /// The resource is a 32-byte key followed by the .env contents XORed with it.
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length <= 32) return "";
        var plain = new byte[bytes.Length - 32];
        for (var i = 0; i < plain.Length; i++) plain[i] = (byte)(bytes[32 + i] ^ bytes[i % 32]);
        return System.Text.Encoding.UTF8.GetString(plain).TrimStart('\uFEFF');
    }

    public static AppConfiguration Parse(string contents)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in contents.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator < 1) continue;
            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
                value = value[1..^1];
            values[line[..separator].Trim()] = value;
        }
        return new(values.GetValueOrDefault("LASTFM_API_KEY", ""), values.GetValueOrDefault("LASTFM_SHARED_SECRET", ""), values.GetValueOrDefault("DISCORD_APPLICATION_ID", ""),
            values.GetValueOrDefault("SPOTIFY_CLIENT_ID", ""), values.GetValueOrDefault("SPOTIFY_CLIENT_SECRET", ""),
            values.GetValueOrDefault("DISCORD_APPLICATION_ID_SPOTIFY", ""), values.GetValueOrDefault("DISCORD_APPLICATION_ID_SOUNDCLOUD", ""),
            values.GetValueOrDefault("DISCORD_APPLICATION_ID_YOUTUBE_MUSIC", ""), values.GetValueOrDefault("DISCORD_APPLICATION_ID_UNTITLED", ""));
    }
}
