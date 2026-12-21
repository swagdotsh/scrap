using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Scrap;

/// Saves a report when scrap quits unexpectedly and shows it the next time scrap opens. Nothing is sent
/// anywhere: the user can review and edit the report before opening a GitHub issue with it.
public static class CrashReporter
{
    public const int KeptReports = 10;
    public const string IssuesUrl = "https://github.com/swagdotsh/scrap/issues/new";
    private static int recorded;

    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scrap", "Crashes");
    private static string PendingPath => Path.Combine(Folder, "pending.crash");

    public static string Header(string? version = null, string? os = null, Architecture? architecture = null) =>
        $"scrap {version ?? typeof(CrashReporter).Assembly.GetName().Version?.ToString(3) ?? "?"} (Windows)\n" +
        $"Windows {os ?? Environment.OSVersion.Version.ToString()}\n" +
        $"{architecture ?? RuntimeInformation.OSArchitecture}\n\n";

    /// Writes the report for an exception that's about to end the process. Only the first one is kept.
    public static void Record(Exception exception, string? message = null)
    {
        if (Interlocked.Exchange(ref recorded, 1) == 1) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PendingPath, Header() + Describe(exception, message));
        }
        catch { }
    }

    public static string Describe(Exception exception, string? message = null)
    {
        var text = $"Exception: {exception.GetType().FullName}\n";
        if (!string.IsNullOrWhiteSpace(exception.Message)) text += $"Reason: {exception.Message.Trim()}\n";
        if (!string.IsNullOrWhiteSpace(message) && message.Trim() != exception.Message.Trim()) text += $"Details: {message.Trim()}\n";
        if (exception.HResult != 0) text += $"HRESULT: 0x{exception.HResult:X8}\n";
        text += "\nBacktrace:\n" + exception + "\n";
        return Sanitize(text);
    }

    /// Leaves out folder names that could identify the person: source paths from the build machine
    /// and the user's profile folder.
    public static string Sanitize(string text, string? profile = null)
    {
        text = Regex.Replace(text, @" in (?:[A-Za-z]:)?[^:\r\n]*[\\/]([^\\/\r\n]+\.cs):line ", " in $1:line ");
        profile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    /// The report from the last run, if scrap crashed. It's moved into the crash reports folder (the 10
    /// newest are kept), so it's only returned once.
    public static CrashReport? TakePendingReport()
    {
        try
        {
            if (!File.Exists(PendingPath)) return null;
            var text = File.ReadAllText(PendingPath);
            var date = new DateTimeOffset(File.GetLastWriteTimeUtc(PendingPath), TimeSpan.Zero);
            File.Move(PendingPath, Path.Combine(Folder, $"scrap-crash-{date.ToLocalTime():yyyy-MM-dd-HHmmss}.txt"), true);
            Prune();
            return text.Trim().Length == 0 ? null : new CrashReport(text, date);
        }
        catch { return null; }
    }

    private static void Prune()
    {
        foreach (var old in Directory.GetFiles(Folder, "scrap-crash-*.txt").OrderDescending(StringComparer.Ordinal).Skip(KeptReports))
            try { File.Delete(old); } catch { }
    }

    public static void RevealReports()
    {
        Directory.CreateDirectory(Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Folder}\"") { UseShellExecute = true });
    }
}

public sealed record CrashReport(string Text, DateTimeOffset Date)
{
    public string Summary => Text.Split('\n').FirstOrDefault(l => l.StartsWith("Exception: ", StringComparison.Ordinal))?.Trim() ?? "Crash";

    public static Uri IssueUrl(string text, int maxBodyLength = 6000)
    {
        var details = text.Length > maxBodyLength ? text[..maxBodyLength] + "\n… (report shortened)" : text;
        var summary = new CrashReport(text, default).Summary;
        var body = $"**What were you doing when scrap quit?**\n\n\n**Crash report**\n```\n{details.TrimEnd()}\n```\n";
        return new Uri($"{CrashReporter.IssuesUrl}?title={Uri.EscapeDataString("Crash (Windows): " + summary)}&body={Uri.EscapeDataString(body)}");
    }
}
