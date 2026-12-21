using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Scrap;

public sealed class Notifier : IDisposable
{
    public const int MilestoneStep = 5000;
    private readonly LastFmClient lastFm;
    private readonly Dictionary<string, int> sessionPlays = new(StringComparer.Ordinal);
    private readonly HashSet<string> checkedArtists = new(StringComparer.Ordinal);
    private bool registered;
    public event Action<string>? OpenPage;

    public bool Milestones { get; set; } = LocalStore.Load("notify-milestones.json", true);
    public bool NewArtists { get; set; } = LocalStore.Load("notify-new-artists.json", true);
    public bool WeeklyReports { get; set; } = LocalStore.Load("notify-weekly-report.json", true);
    public bool ListensReminders { get; set; } = LocalStore.Load("notify-listens-refresh.json", true);

    public Notifier(LastFmClient lastFm)
    {
        this.lastFm = lastFm;
        try
        {
            if (!AppNotificationManager.IsSupported()) return;
            AppNotificationManager.Default.NotificationInvoked += (_, args) =>
            {
                if (args.Arguments.TryGetValue("page", out var page)) OpenPage?.Invoke(page);
            };
            AppNotificationManager.Default.Register();
            registered = true;
        }
        catch { registered = false; }
    }

    public void SavePreferences()
    {
        LocalStore.Save("notify-milestones.json", Milestones);
        LocalStore.Save("notify-new-artists.json", NewArtists);
        LocalStore.Save("notify-weekly-report.json", WeeklyReports);
        LocalStore.Save("notify-listens-refresh.json", ListensReminders);
    }

    public async Task RefreshAsync()
    {
        CheckWeeklyReport();
        try { CheckListensReminder(); } catch { }
        await CheckMilestoneAsync();
    }

    /// Two weeks after a "Your listens" scan, a reminder to rescan, once per scan. Checked every hour, since
    /// notifications can't be scheduled ahead of time here like on the Mac.
    public void CheckListensReminder()
    {
        if (!ListensReminders || lastFm.Username is not { } user || YourListens.Shared.Index(user) is not { } index) return;
        if (DateTimeOffset.UtcNow - index.ScannedAt < YourListens.ReminderInterval) return;
        var reminded = LocalStore.Load("listens-reminders.json", new Dictionary<string, DateTimeOffset>());
        var key = user.ToLowerInvariant();
        if (reminded.TryGetValue(key, out var scan) && scan >= index.ScannedAt) return;
        reminded[key] = index.ScannedAt;
        LocalStore.Save("listens-reminders.json", reminded);
        Post("Time to refresh your listens", "It's been 2 weeks. Rescan your library in scrap's settings so Your listens includes your latest scrobbles.", "settings");
    }

    public void CheckWeeklyReport()
    {
        var now = DateTimeOffset.UtcNow;
        var latest = ReportSchedule.Latest(now);
        var last = LocalStore.Load("last-weekly-report.json", DateTimeOffset.MinValue);
        if (last >= latest) return;
        LocalStore.Save("last-weekly-report.json", latest);
        if (last == DateTimeOffset.MinValue || !WeeklyReports || now - latest > TimeSpan.FromDays(1)) return;
        var today = DateTime.Now;
        Post("Your weekly report is ready", $"See your top artist, album and track for {ReportPeriod.Latest(ReportKind.Week, latest.LocalDateTime).Title(today)}.", "reports");
        // Monthly and yearly reports come out on the first Friday after the month or year ends.
        foreach (var kind in new[] { ReportKind.Month, ReportKind.Year })
        {
            var period = ReportPeriod.Latest(kind, latest.LocalDateTime);
            if ((period.ReleaseDate - latest).Duration() < TimeSpan.FromMinutes(1))
                Post($"Your {(kind == ReportKind.Month ? "monthly" : "yearly")} report is ready", $"See your listening clock, busiest day and top music for {period.Title(today)}.", "reports");
        }
    }

    public async Task CheckMilestoneAsync()
    {
        if (!lastFm.Connected || lastFm.Username is not { } user) return;
        try
        {
            var info = await lastFm.RequestAsync(new() { ["method"] = "user.getInfo", ["user"] = user });
            if (MusicPresentation.Count(info["user"]?["playcount"]) is not { } plays) return;
            var reached = plays / MilestoneStep * MilestoneStep;
            var milestones = LocalStore.Load("milestones.json", new Dictionary<string, long>());
            var key = user.ToLowerInvariant();
            var first = !milestones.TryGetValue(key, out var previous);
            if (!first && reached <= previous) return;
            milestones[key] = reached;
            LocalStore.Save("milestones.json", milestones);
            if (!first && Milestones && reached > 0)
                Post($"{reached:N0} scrobbles!", $"You just passed {reached:N0} scrobbles on last.fm.", "profile");
        }
        catch { }
    }

    public void DidScrobble(PlayingTrack track)
    {
        if (lastFm.Username is not { } user) return;
        var artist = track.Artist.ToLowerInvariant();
        // Plays and discoveries are counted per account, since an artist can be new to one account but not another.
        var accountArtist = user.ToLowerInvariant() + "|" + artist;
        sessionPlays[accountArtist] = sessionPlays.GetValueOrDefault(accountArtist) + 1;
        if (sessionPlays.Values.Sum() % 10 == 0) _ = CheckMilestoneAsync();
        if (!NewArtists || !checkedArtists.Add(accountArtist)) return;
        var notified = LocalStore.Load("notified-new-artists.json", new HashSet<string>(StringComparer.Ordinal));
        if (notified.Contains(artist) || notified.Contains(accountArtist)) return;
        _ = CheckNewArtistAsync(track, accountArtist, user, notified);
    }

    private async Task CheckNewArtistAsync(PlayingTrack track, string accountArtist, string user, HashSet<string> notified)
    {
        try
        {
            var json = await lastFm.RequestAsync(new() { ["method"] = "artist.getInfo", ["artist"] = track.Artist, ["username"] = user });
            if (MusicPresentation.Count(json["artist"]?["stats"]?["userplaycount"]) is not { } total || total > sessionPlays.GetValueOrDefault(accountArtist, 1)) return;
            notified.Add(accountArtist);
            LocalStore.Save("notified-new-artists.json", notified);
            Post("New artist discovered", $"You scrobbled {track.Artist} for the first time.", "reports");
        }
        catch { }
    }

    private void Post(string title, string body, string page)
    {
        if (!registered) return;
        try { AppNotificationManager.Default.Show(new AppNotificationBuilder().AddArgument("page", page).AddText(title).AddText(body).BuildNotification()); }
        catch { }
    }

    public void Dispose()
    {
        if (!registered) return;
        try { AppNotificationManager.Default.Unregister(); } catch { }
        registered = false;
    }
}
