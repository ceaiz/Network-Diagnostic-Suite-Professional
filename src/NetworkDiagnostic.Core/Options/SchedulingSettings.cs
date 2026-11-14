namespace NetworkDiagnostic.Core.Options;

/// <summary>
/// Scheduled diagnostics (v1.8.0): run a Quick or Full diagnostic automatically
/// on a fixed interval while the app is running, and optionally export a
/// Technical report (JSON/TXT/HTML/XLSX) for every run. Off by default.
/// <see cref="LastRunUtc"/> is runtime state persisted alongside the settings
/// so the schedule survives restarts; it is written by the scheduler service,
/// not edited by hand.
/// </summary>
public sealed class SchedulingSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>"Quick" or "Full" (anything else is treated as "Quick").</summary>
    public string RunKind { get; set; } = "Quick";
    /// <summary>Target host/IP for the run; blank uses the default target.</summary>
    public string Target { get; set; } = string.Empty;
    /// <summary>Hours between runs, 1–168. Values outside the range disable scheduling.</summary>
    public int EveryHours { get; set; } = 24;
    public bool ExportReport { get; set; } = true;
    /// <summary>Register the schedule with Windows Task Scheduler (v1.9.0) so
    /// runs happen even while the app is closed: the task launches the app
    /// with --scheduled-run, which performs one run headlessly and exits.
    /// The in-app timer stays off for this schedule while this is set.</summary>
    public bool UseTaskScheduler { get; set; } = false;
    public DateTimeOffset? LastRunUtc { get; set; }
}

/// <summary>Pure schedule arithmetic for <see cref="SchedulingSettings"/>.</summary>
public static class SchedulePlanner
{
    public static bool IsValidInterval(int hours) => hours is >= 1 and <= 168;

    /// <summary>
    /// When the next run is due, or null when scheduling is off (or the interval
    /// is invalid). A schedule that never ran is due immediately; an overdue
    /// schedule is due immediately too — a single catch-up run, never a burst.
    /// </summary>
    public static DateTimeOffset? NextRunUtc(SchedulingSettings? settings, DateTimeOffset nowUtc)
    {
        if (settings is null || !settings.Enabled || !IsValidInterval(settings.EveryHours))
            return null;
        if (settings.LastRunUtc is null) return nowUtc;
        var next = settings.LastRunUtc.Value + TimeSpan.FromHours(settings.EveryHours);
        return next <= nowUtc ? nowUtc : next;
    }

    public static bool IsDue(SchedulingSettings? settings, DateTimeOffset nowUtc) =>
        NextRunUtc(settings, nowUtc) is { } next && next <= nowUtc;
}
