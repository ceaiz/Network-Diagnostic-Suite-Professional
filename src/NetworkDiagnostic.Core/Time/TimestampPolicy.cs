using System.Globalization;

namespace NetworkDiagnostic.Core.Time;

/// <summary>
/// The app's single timestamp policy (v2.7.0, Phase 0.1 — the Live Monitoring
/// clock defect).
///
/// Policy: timestamps are created, stored and passed around as unambiguous
/// <see cref="DateTimeOffset"/> instants (UTC at creation). Conversion to a
/// wall-clock time happens ONLY at the presentation boundary, exactly once,
/// through the members of this class, so every screen shows the same local
/// time — the Windows system clock.
///
/// Why this class exists: ScottPlot's <c>DateTimeTicksBottom</c> axis labels
/// the raw OADate numbers it is given as naive wall-clock times. ChartView
/// used to plot <c>time.UtcDateTime.ToOADate()</c>, so the chart axis showed
/// UTC while the tooltip in the same control showed local time — the axis
/// disagreed with the system clock by the local UTC offset. Plotting the
/// LOCAL wall clock (<see cref="ToAxisValue(DateTimeOffset)"/>) makes the
/// axis labels read as local time, matching the tooltip and the clock.
/// </summary>
public static class TimestampPolicy
{
    /// <summary>
    /// The one presentation conversion: the wall-clock <see cref="DateTime"/>
    /// (Kind <see cref="DateTimeKind.Unspecified"/>) of <paramref name="time"/>
    /// in <paramref name="zone"/>. Converting an instant that is already
    /// expressed in <paramref name="zone"/> is a no-op, so applying this to a
    /// local timestamp never double-converts it.
    /// </summary>
    public static DateTime ToWallClock(DateTimeOffset time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return TimeZoneInfo.ConvertTime(time, zone).DateTime;
    }

    /// <summary><see cref="ToWallClock(DateTimeOffset, TimeZoneInfo)"/> in the
    /// machine's local time zone (the Windows system clock's zone).</summary>
    public static DateTime ToLocalWallClock(DateTimeOffset time) => ToWallClock(time, TimeZoneInfo.Local);

    /// <summary>
    /// The ScottPlot axis value for a timestamped point: the OADate of its
    /// wall clock in <paramref name="zone"/>. A DateTime axis interprets the
    /// number as a naive wall-clock time, so the value must be built from the
    /// wall clock the user should see — never from the UTC clock.
    /// </summary>
    public static double ToAxisValue(DateTimeOffset time, TimeZoneInfo zone) =>
        ToWallClock(time, zone).ToOADate();

    /// <summary><see cref="ToAxisValue(DateTimeOffset, TimeZoneInfo)"/> in the
    /// machine's local time zone. This is the conversion ChartView uses.</summary>
    public static double ToAxisValue(DateTimeOffset time) => ToAxisValue(time, TimeZoneInfo.Local);

    /// <summary>
    /// The storage format used by the SQLite repositories: the round-trip
    /// ("O") format with the offset preserved, culture-invariant. The instant
    /// — and the offset it was recorded with — survive a round trip exactly.
    /// </summary>
    public static string FormatForStorage(DateTimeOffset time) =>
        time.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Parses a value written by <see cref="FormatForStorage"/>,
    /// preserving the stored offset (no local-zone reinterpretation).</summary>
    public static DateTimeOffset ParseStored(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
