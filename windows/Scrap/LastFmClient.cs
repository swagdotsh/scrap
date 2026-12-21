using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Scrap;

public sealed class LastFmClient : IDisposable
{
    public const int MaxAccounts = LastFmAccount.MaxAccounts;
    private const string SessionResource = "Scrap.LastFm.Session", AccountsResource = "Scrap.LastFm.Accounts";
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private string apiKey = "", sharedSecret = "", sessionKey = "";
    private List<Submission> queue = [];
    public string? Username { get; private set; }
    /// Saved accounts, in the order they were added. One of them is active and gets new scrobbles.
    public IReadOnlyList<LastFmAccount> Accounts { get; private set; } = [];
    public bool CanAddAccount => Accounts.Count < MaxAccounts;
    /// Whether last.fm answered the latest request; null before the first one.
    public bool? Reachable { get; private set; }
    public event Action? ReachabilityChanged;
    public string? PendingToken { get; private set; }
    public bool Configured => apiKey.Length > 0 && sharedSecret.Length > 0;
    public bool Connected => Configured && sessionKey.Length > 0 && Username != null;
    public bool Paused { get; set; }
    public int PendingCount => queue.Count(s => SessionKeyFor(s.Username) != null);
    public string Status { get; private set; } = "Connect your last.fm account to start scrobbling.";
    public event Action? AccountChanged;
    public event Action<PlayingTrack>? Scrobbled;

    public void Initialize()
    {
        var configuration = AppConfiguration.Load();
        apiKey = configuration.ApiKey;
        sharedSecret = configuration.SharedSecret;
        var session = LocalStore.Credential(SessionResource);
        if (session is { } saved) { Username = saved.User; sessionKey = saved.Secret; }
        Accounts = LoadAccounts();
        // scrap 1.8 and earlier only saved the active session.
        if (session is { } active && LastFmAccount.Adding(new LastFmAccount(active.User, active.Secret), Accounts) is { } merged && merged.Count != Accounts.Count)
        {
            try { SaveAccounts(merged); Accounts = merged; } catch { }
        }
        queue = LocalStore.Load<List<Submission>>("pending.json", []);
        if (Connected) Status = $"Connected as {Username}.";
        else if (!Configured) Status = "Add last.fm credentials to .env and rebuild scrap.";
    }

    public async Task<Uri> BeginAuthAsync()
    {
        var result = await RequestAsync(new() { ["method"] = "auth.getToken" });
        PendingToken = Text(result["token"]);
        if (PendingToken.Length == 0) throw new InvalidOperationException("last.fm returned no token.");
        return new Uri($"https://www.last.fm/api/auth/?api_key={Uri.EscapeDataString(apiKey)}&token={Uri.EscapeDataString(PendingToken)}");
    }

    public async Task CompleteAuthAsync()
    {
        if (PendingToken == null) throw new InvalidOperationException("Connect last.fm first.");
        var result = await RequestAsync(new() { ["method"] = "auth.getSession", ["token"] = PendingToken });
        var key = Text(result["session"]?["key"]);
        var user = Text(result["session"]?["name"]);
        if (key.Length == 0 || user.Length == 0) throw new InvalidOperationException("last.fm returned no session.");
        var account = new LastFmAccount(user, key);
        if (LastFmAccount.Adding(account, Accounts) is not { } updated)
        {
            PendingToken = null;
            AccountChanged?.Invoke();
            throw new InvalidOperationException($"You can save up to {MaxAccounts} last.fm accounts. Remove one in Settings > last.fm Accounts, then add {user} again.");
        }
        SaveAccounts(updated);
        Accounts = updated;
        Activate(account);
        PendingToken = null;
        Status = $"Connected as {user}.";
        AccountChanged?.Invoke();
    }

    public void CancelAuth() { PendingToken = null; AccountChanged?.Invoke(); }

    public void SwitchAccount(string id)
    {
        if (Accounts.FirstOrDefault(a => a.Id == id) is not { } account) return;
        if (Connected && account.Id == Username!.ToLowerInvariant()) return;
        Activate(account);
        PendingToken = null;
        Status = $"Switched to {account.Username}.";
        AccountChanged?.Invoke();
    }

    /// Signing out removes the active account and switches to the next saved one, if there is one.
    public void SignOut()
    {
        if (Username is { } user && Accounts.Any(a => a.Id == user.ToLowerInvariant())) { RemoveAccount(user.ToLowerInvariant()); return; }
        ClearActive();
        Status = "Signed out. last.fm data removed from this PC.";
        AccountChanged?.Invoke();
    }

    public void RemoveAccount(string id)
    {
        if (Accounts.FirstOrDefault(a => a.Id == id) is not { } account) return;
        var remaining = Accounts.Where(a => a.Id != id).ToList();
        SaveAccounts(remaining);
        Accounts = remaining;
        if (id != Username?.ToLowerInvariant()) { Status = $"Removed {account.Username}."; AccountChanged?.Invoke(); return; }
        if (remaining.FirstOrDefault() is { } next)
        {
            Activate(next);
            Status = $"Signed out of {account.Username}. Switched to {next.Username}.";
        }
        else
        {
            ClearActive();
            Status = "Signed out. last.fm data removed from this PC.";
        }
        AccountChanged?.Invoke();
    }

    public void RemoveAllAccounts()
    {
        SaveAccounts([]);
        Accounts = [];
        ClearActive();
        Status = "Signed out. All last.fm accounts removed from this PC.";
        AccountChanged?.Invoke();
    }

    private void Activate(LastFmAccount account)
    {
        LocalStore.SaveCredential(SessionResource, account.Username, account.SessionKey);
        sessionKey = account.SessionKey; Username = account.Username;
        SetReachable(null);
    }

    private void ClearActive()
    {
        LocalStore.ClearCredential(SessionResource);
        sessionKey = ""; Username = null; PendingToken = null;
        SetReachable(null);
    }

    private static List<LastFmAccount> LoadAccounts()
    {
        try
        {
            return LocalStore.Credential(AccountsResource) is { } saved
                ? System.Text.Json.JsonSerializer.Deserialize<List<LastFmAccount>>(saved.Secret) ?? [] : [];
        }
        catch { return []; }
    }

    private static void SaveAccounts(IReadOnlyList<LastFmAccount> accounts)
    {
        if (accounts.Count == 0) LocalStore.ClearCredential(AccountsResource);
        else LocalStore.SaveCredential(AccountsResource, "accounts", System.Text.Json.JsonSerializer.Serialize(accounts));
    }

    private string? SessionKeyFor(string user)
    {
        var id = user.ToLowerInvariant();
        if (Connected && id == Username!.ToLowerInvariant()) return sessionKey;
        return Accounts.FirstOrDefault(a => a.Id == id)?.SessionKey;
    }

    /// Checks whether last.fm can be reached, for the connection status.
    public async Task CheckConnectionAsync()
    {
        if (!Connected) return;
        try { await RequestAsync(new() { ["method"] = "user.getInfo", ["user"] = Username! }); } catch { }
    }

    private void SetReachable(bool? value)
    {
        if (Reachable == value) return;
        Reachable = value;
        ReachabilityChanged?.Invoke();
    }

    public void Enqueue(PlayingTrack track, DateTimeOffset startedAt)
    {
        if (!Connected || Paused) return;
        var next = new List<Submission>(queue) { new(track, startedAt.ToUnixTimeSeconds(), Username!) };
        LocalStore.Save("pending.json", next);
        queue = next;
    }

    public async Task NowPlayingAsync(PlayingTrack track)
    {
        if (!Connected || Paused) return;
        var args = Metadata(track, "track.updateNowPlaying");
        await RequestAsync(args, true);
    }

    public async Task RetryAsync()
    {
        if (!Configured || Paused || !await sendLock.WaitAsync(0)) return;
        try
        {
            // Scrobbles go to the account that was active when they were played, as long as it's still saved.
            var skipped = new HashSet<string>();
            while (!Paused)
            {
                var item = queue.FirstOrDefault(s => !skipped.Contains(s.Username.ToLowerInvariant()) && SessionKeyFor(s.Username) != null);
                if (item == null || SessionKeyFor(item.Username) is not { } itemKey) return;
                var args = Metadata(item.Track, "track.scrobble");
                args["sk"] = itemKey;
                args["timestamp"] = item.Timestamp.ToString(CultureInfo.InvariantCulture);
                JsonNode result;
                try { result = await RequestAsync(args, true); }
                catch (LastFmException e) when (e.Code == 9)
                {
                    skipped.Add(item.Username.ToLowerInvariant());
                    Status = $"{e.Message} Scrobbles for {item.Username} are saved, and scrap sends them once last.fm accepts the account again.";
                    continue;
                }
                if (result["scrobbles"]?["@attr"]?["accepted"] == null)
                    throw new InvalidOperationException("Unexpected response; scrobble retained for retry.");
                var next = new List<Submission>(queue);
                next.Remove(item);
                LocalStore.Save("pending.json", next);
                queue = next;
                var accepted = Text(result["scrobbles"]?["@attr"]?["accepted"]) == "1";
                var active = string.Equals(item.Username, Username, StringComparison.OrdinalIgnoreCase);
                Status = accepted ? $"Scrobbled {item.Track.Title}{(active ? "" : " to " + item.Username)}."
                    : $"last.fm ignored {item.Track.Title}" + (MusicPresentation.IgnoredReason(result["scrobbles"]?["scrobble"]) is { } reason ? ": " + reason : ".");
                if (accepted && active) Scrobbled?.Invoke(item.Track);
            }
        }
        finally { sendLock.Release(); }
    }

    public async Task<bool> IsLovedAsync(PlayingTrack track)
    {
        if (!Connected) throw new InvalidOperationException("Connect last.fm first.");
        var result = await RequestAsync(new() { ["method"] = "track.getInfo", ["artist"] = track.Artist, ["track"] = track.Title, ["username"] = Username! });
        return TrackLove.Parse(result);
    }

    public async Task LoveAsync(PlayingTrack track, bool loved)
    {
        if (!Connected) throw new InvalidOperationException("Connect last.fm first.");
        await RequestAsync(Metadata(track, loved ? "track.love" : "track.unlove"), true);
        Status = loved ? $"Loved {track.Title}." : $"Unloved {track.Title}.";
    }

    public async Task<JsonNode> TrackTagsAsync(PlayingTrack track, bool community = false)
    {
        var method = community ? "track.getTopTags" : "track.getTags";
        var args = new Dictionary<string, string> { ["method"] = method, ["artist"] = track.Artist, ["track"] = track.Title };
        if (!community && Username != null) args["user"] = Username;
        return await RequestAsync(args);
    }

    public async Task<JsonNode> ArtistTagsAsync(string artist, bool community = false)
    {
        var method = community ? "artist.getTopTags" : "artist.getTags";
        var args = new Dictionary<string, string> { ["method"] = method, ["artist"] = artist };
        if (!community && Username != null) args["user"] = Username;
        return await RequestAsync(args);
    }

    public Task AddTrackTagsAsync(PlayingTrack track, IEnumerable<string> tags) => AddTagsAsync("track.addTags", new() { ["artist"] = track.Artist, ["track"] = track.Title }, tags);
    public Task AddArtistTagsAsync(string artist, IEnumerable<string> tags) => AddTagsAsync("artist.addTags", new() { ["artist"] = artist }, tags);

    private async Task AddTagsAsync(string method, Dictionary<string, string> args, IEnumerable<string> tags)
    {
        if (!Connected) throw new InvalidOperationException("Connect last.fm first.");
        var values = tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        if (values.Length == 0) throw new InvalidOperationException("Enter at least one tag.");
        args["method"] = method; args["tags"] = string.Join(',', values); args["sk"] = sessionKey;
        await RequestAsync(args, true);
    }

    private Dictionary<string, string> Metadata(PlayingTrack track, string method)
    {
        var args = new Dictionary<string, string> { ["method"] = method, ["track"] = track.Title, ["artist"] = track.Artist, ["album"] = track.Album, ["sk"] = sessionKey };
        if (track.Duration is > 0) args["duration"] = ((int)track.Duration.Value).ToString(CultureInfo.InvariantCulture);
        return args;
    }

    public async Task<JsonNode> RequestAsync(Dictionary<string, string> args, bool post = false)
    {
        if (!Configured) throw new InvalidOperationException("Add your last.fm API key and shared secret to .env and rebuild scrap.");
        args = new(args) { ["api_key"] = apiKey };
        var signature = string.Concat(args.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + p.Value)) + sharedSecret;
        args["api_sig"] = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(signature))).ToLowerInvariant();
        args["format"] = "json";
        using var form = new FormUrlEncodedContent(args);
        using var request = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get,
            "https://ws.audioscrobbler.com/2.0/" + (post ? "" : "?" + await form.ReadAsStringAsync()));
        if (post) request.Content = form;
        HttpResponseMessage response;
        try { response = await http.SendAsync(request); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { SetReachable(false); throw; }
        using var _ = response;
        JsonNode json;
        try { json = JsonNode.Parse(await response.Content.ReadAsStringAsync()) ?? throw new System.Text.Json.JsonException(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or HttpRequestException or TaskCanceledException)
        {
            SetReachable(false);
            throw new InvalidOperationException("last.fm sent an unexpected response. Try again later.", e);
        }
        if (json["error"] != null)
        {
            var code = (int)(MusicPresentation.Count(json["error"]) ?? 0);
            // Error 9 ("invalid session key") doesn't sign the account out: last.fm session keys never expire, and a
            // one-off error 9 used to silently sign scrap out. scrap counts as offline instead, and scrobbles stay
            // queued until last.fm accepts the key again.
            var invalidSession = code == 9 && sessionKey.Length > 0 && args.TryGetValue("sk", out var used) && used == sessionKey;
            // 11 and 16 mean last.fm is down or having trouble; any other error means it answered.
            SetReachable(code is not (11 or 16) && !invalidSession);
            throw new LastFmException(code, Text(json["message"]));
        }
        SetReachable((int)response.StatusCode < 500);
        response.EnsureSuccessStatusCode();
        return json;
    }

    public static string Text(JsonNode? node) => node?.ToString() ?? "";
    public static IEnumerable<JsonNode> Rows(JsonNode? node) => node is JsonArray array ? array.OfType<JsonNode>() : node == null ? [] : [node];
    public void Dispose() => http.Dispose();
}
