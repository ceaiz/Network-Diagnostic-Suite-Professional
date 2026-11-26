using System.Globalization;

namespace NetworkDiagnostic.Core.Options;

/// <summary>
/// Weekly report (v1.9.0): once a week, on the configured day at/after
/// the configured local time, the app generates an uptime summary of the last
/// 7 days. (v2.6.0: remote delivery was removed; the report is generated
/// as a local PDF file only — see WeeklyReportService.)
/// <see cref="LastSentWeekKey"/>
/// is runtime state (ISO week "yyyy-Www") persisted by the generating service so
/// a week is reported once even across restarts.
/// </summary>
public sealed class WeeklyReportSettings
{
    public bool Enabled { get; set; }
    /// <summary>Day name ("Monday".."Sunday", case-insensitive). Invalid = Monday.</summary>
    public string Day { get; set; } = "Monday";
    /// <summary>Local wall-clock "HH:mm". Invalid = 08:00.</summary>
    public string Time { get; set; } = "08:00";
    public string? LastSentWeekKey { get; set; }
    /// <summary>v2.6.0 (Phase 3, item 6): folder the scheduled PDF report is
    /// saved to. Empty = the app's report directory (AppSettings.ReportDirectory
    /// via OutputPaths). The report is saved locally only — never sent.</summary>
    public string OutputFolder { get; set; } = string.Empty;
}

public static class WeeklyReportPlanner
{
    public static DayOfWeek ParseDay(string? day) =>
        Enum.TryParse<DayOfWeek>(day?.Trim(), ignoreCase: true, out var parsed) ? parsed : DayOfWeek.Monday;

    public static TimeSpan ParseTime(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            var parts = text.Trim().Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m)
                && h is >= 0 and <= 23 && m is >= 0 and <= 59)
                return new TimeSpan(h, m, 0);
        }
        return new TimeSpan(8, 0, 0);
    }

    /// <summary>ISO-8601 week key for a local date, e.g. "2026-W47".</summary>
    public static string WeekKey(DateTimeOffset local) =>
        $"{ISOWeek.GetYear(local.DateTime)}-W{ISOWeek.GetWeekOfYear(local.DateTime):D2}";

    /// <summary>True when the weekly report is due at <paramref name="nowLocal"/>:
    /// enabled, the configured weekday, at/after the configured time, and this
    /// ISO week not yet reported (a missed week is sent late, once, rather than never).</summary>
    public static bool IsDue(WeeklyReportSettings? settings, DateTimeOffset nowLocal)
    {
        if (settings is null || !settings.Enabled) return false;
        if (string.Equals(settings.LastSentWeekKey, WeekKey(nowLocal), StringComparison.Ordinal)) return false;
        // Due from the configured moment until the end of that day; if the app
        // was closed then, the next launch still sends it (the key check above
        // stops at one send per week, and next week's key takes over).
        var dueDay = ParseDay(settings.Day);
        var daysSinceDueDay = ((int)nowLocal.DayOfWeek - (int)dueDay + 7) % 7;
        if (daysSinceDueDay == 0 && nowLocal.TimeOfDay < ParseTime(settings.Time)) return false;
        return true;
    }
}
