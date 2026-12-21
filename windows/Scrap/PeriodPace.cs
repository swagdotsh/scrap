using System.Globalization;
using System.Text.Json.Nodes;

namespace Scrap;

/// Scrobbles so far this week, month or year, compared per day with the whole previous one. Times are local.
public sealed record PeriodPace(string PeriodKey, DateTime CurrentStart, DateTime Now, DateTime PreviousStart, DateTime PreviousEnd, long CurrentCount, long PreviousCount)
{
    public enum Trend { More, Less, Same }

    public int CurrentDays => DayCount(CurrentStart, Now);
    public int PreviousDays => DayCount(PreviousStart, PreviousEnd.AddSeconds(-1));
    public double CurrentAverage => (double)CurrentCount / Math.Max(1, CurrentDays);
    public double PreviousAverage => (double)PreviousCount / Math.Max(1, PreviousDays);

    /// Within 10% either way counts as "around the same".
    public Trend Direction
    {
        get
        {
            if (PreviousAverage <= 0) return CurrentAverage > 0 ? Trend.More : Trend.Same;
            var ratio = CurrentAverage / PreviousAverage;
            return ratio > 1.1 ? Trend.More : ratio < 0.9 ? Trend.Less : Trend.Same;
        }
    }

    public string Summary
    {
        get
        {
            if (Noun(PeriodKey) is not { } noun) return "";
            var comparison = Direction switch
            {
                Trend.More => "more scrobbles per day than",
                Trend.Less => "fewer scrobbles per day than",
                _ => "around the same scrobbles per day as"
            };
            return $"So far this {noun}, you're averaging {comparison} you did last {noun}.";
        }
    }

    public string CurrentLabel
    {
        get
        {
            if (Noun(PeriodKey) is not { } noun) return "";
            if (CurrentStart.Date == Now.Date) return $"This {noun} (Today)";
            return $"This {noun} ({Day(CurrentStart)} – Today)";
        }
    }

    public string PreviousLabel
    {
        get
        {
            if (Noun(PeriodKey) is not { } noun) return "";
            if (PeriodKey == "thisyear") return $"Last year ({PreviousStart.Year.ToString(CultureInfo.CurrentCulture)})";
            return $"Last {noun} ({Day(PreviousStart)} – {Day(PreviousEnd.AddSeconds(-1))})";
        }
    }

    private static string Day(DateTime date) => date.ToString("d MMM", CultureInfo.CurrentCulture);

    /// Calendar days touched from `start` through `end`, counting both.
    public static int DayCount(DateTime start, DateTime end) => Math.Max(1, (end.Date - start.Date).Days + 1);

    public static string? Noun(string key) => key switch { "thisweek" => "week", "thismonth" => "month", "thisyear" => "year", _ => null };

    /// The start of this week, month or year. Weeks start on the first day of the week from Windows' regional
    /// format (Settings > Time & language > Language & region), like the rest of Windows.
    public static DateTime? StartOf(string key, DateTime now, DayOfWeek? firstDayOfWeek = null)
    {
        switch (key)
        {
            case "thisweek":
                var first = firstDayOfWeek ?? CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
                var back = ((int)now.DayOfWeek - (int)first + 7) % 7;
                return now.Date.AddDays(-back);
            case "thismonth": return new DateTime(now.Year, now.Month, 1);
            case "thisyear": return new DateTime(now.Year, 1, 1);
            default: return null;
        }
    }

    /// This period so far and the whole previous one; the previous one ends where this one starts.
    public static (DateTime CurrentStart, DateTime PreviousStart, DateTime PreviousEnd)? Intervals(string key, DateTime now, DayOfWeek? firstDayOfWeek = null)
    {
        if (StartOf(key, now, firstDayOfWeek) is not { } start) return null;
        var previous = key switch { "thisweek" => start.AddDays(-7), "thismonth" => start.AddMonths(-1), _ => start.AddYears(-1) };
        return (start, previous, start);
    }

    public static DateTimeOffset Local(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(time));

    public static async Task<long> ScrobbleCountAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string user, DateTimeOffset from, DateTimeOffset to)
    {
        var json = await request(new()
        {
            ["method"] = "user.getRecentTracks", ["user"] = user, ["limit"] = "1",
            ["from"] = from.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ["to"] = to.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
        });
        return MusicPresentation.Count(json["recenttracks"]?["@attr"]?["total"]) ?? 0;
    }

    public static async Task<PeriodPace?> LoadAsync(Func<Dictionary<string, string>, Task<JsonNode>> request, string user, string key, DateTime now)
    {
        if (Intervals(key, now) is not { } ranges) return null;
        var current = ScrobbleCountAsync(request, user, Local(ranges.CurrentStart), Local(now));
        var previous = ScrobbleCountAsync(request, user, Local(ranges.PreviousStart), Local(ranges.PreviousEnd).AddSeconds(-1));
        return new PeriodPace(key, ranges.CurrentStart, now, ranges.PreviousStart, ranges.PreviousEnd, await current, await previous);
    }
}
