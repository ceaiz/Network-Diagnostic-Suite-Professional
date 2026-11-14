namespace NetworkDiagnostic.Core.Options;

/// <summary>
/// One maintenance window (v1.9.0): a recurring weekly time span during which
/// monitoring alerts are suppressed (samples are still collected and recorded;
/// only the alert notifications are silenced). Times are local wall-clock
/// "HH:mm"; a window whose end is not after its start wraps past midnight and
/// belongs to the day it starts on. An empty <see cref="Days"/> list means
/// every day.
/// </summary>
public sealed class MaintenanceWindow
{
    public string Start { get; set; } = "22:00";
    public string End { get; set; } = "06:00";
    /// <summary>Day names ("Mon".."Sun", case-insensitive). Empty = every day.</summary>
    public List<string> Days { get; set; } = [];
}

public static class MaintenanceSchedule
{
    /// <summary>True when <paramref name="now"/> (local time is used) falls in
    /// any of the windows. Malformed windows are ignored, never suppress.</summary>
    public static bool IsSuppressed(DateTimeOffset now, IReadOnlyList<MaintenanceWindow>? windows)
    {
        if (windows is null || windows.Count == 0) return false;
        foreach (var window in windows)
        {
            if (window is not null && Contains(now, window)) return true;
        }
        return false;
    }

    private static bool Contains(DateTimeOffset now, MaintenanceWindow window)
    {
        if (!TryParseTime(window.Start, out var start) || !TryParseTime(window.End, out var end)) return false;
        if (start == end) return false;
        var time = now.TimeOfDay;
        if (end > start)
        {
            // Same-day window: [start, end) on a listed day.
            return time >= start && time < end && DayMatches(now.DayOfWeek, window);
        }
        // Overnight window: [start, 24:00) on a listed day, plus [00:00, end)
        // belonging to the window that started the previous day.
        if (time >= start) return DayMatches(now.DayOfWeek, window);
        if (time < end) return DayMatches(now.AddDays(-1).DayOfWeek, window);
        return false;
    }

    private static bool DayMatches(DayOfWeek day, MaintenanceWindow window)
    {
        if (window.Days is null || window.Days.Count == 0) return true;
        var wanted = day.ToString()[..3];
        foreach (var entry in window.Days)
        {
            if (!string.IsNullOrWhiteSpace(entry)
                && string.Equals(entry.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return false;
        if (h is < 0 or > 23 || m is < 0 or > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }
}
