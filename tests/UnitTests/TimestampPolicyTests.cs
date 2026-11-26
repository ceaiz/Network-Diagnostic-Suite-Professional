using System.Globalization;
using NetworkDiagnostic.Core.Time;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.0 Phase 0.1 — the Live Monitoring clock defect. The chart axis plotted
/// UTC OADate values while ScottPlot's DateTimeTicksBottom labels axis values
/// as naive wall-clock times, so the axis disagreed with the Windows system
/// clock (and with the chart's own tooltip) by the local UTC offset.
///
/// These tests pin the single policy in <see cref="TimestampPolicy"/>:
/// unambiguous <see cref="DateTimeOffset"/> instants internally, one local
/// conversion at the presentation boundary. Every test controls the time zone
/// explicitly (custom zones / fixed offsets); none depends on the machine's
/// local zone — except the final one, which deliberately checks that the
/// machine-local overload agrees with <see cref="DateTimeOffset.ToLocalTime()"/>
/// (the conversion every other screen uses), whatever zone the machine is in.
/// </summary>
public sealed class TimestampPolicyTests
{
    // A fixed +03:30 zone (Tehran's current offset, no DST since 2022).
    private static readonly TimeZoneInfo Plus0330 = TimeZoneInfo.CreateCustomTimeZone(
        "Test/Plus0330", TimeSpan.FromMinutes(210), "Test +03:30", "Test +03:30");

    // A zone with a spring-forward / fall-back DST rule: base +01:00, DST +1h,
    // from the last Sunday of March 02:00 to the last Sunday of October 03:00.
    private static readonly TimeZoneInfo DstZone = CreateDstZone();

    private static TimeZoneInfo CreateDstZone()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(
            new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(
            new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone(
            "Test/Dst", TimeSpan.FromHours(1), "Test DST", "Test DST standard", "Test DST daylight", [rule]);
    }

    [Fact]
    public void Utc_timestamp_renders_as_local_wall_time_on_the_chart_axis()
    {
        // 09:00 UTC is 12:30 on the wall clock in +03:30.
        var utc = new DateTimeOffset(2026, 6, 15, 9, 0, 0, TimeSpan.Zero);

        var wall = TimestampPolicy.ToWallClock(utc, Plus0330);
        Assert.Equal(new DateTime(2026, 6, 15, 12, 30, 0), wall);

        // The axis value must be the OADate of the WALL clock: a DateTime axis
        // reads the number back with DateTime.FromOADate and labels it as-is.
        var axis = TimestampPolicy.ToAxisValue(utc, Plus0330);
        Assert.Equal(new DateTime(2026, 6, 15, 12, 30, 0).ToOADate(), axis);
        Assert.Equal(wall, DateTime.FromOADate(axis));

        // Regression guard: the old code plotted the UTC clock on the axis.
        Assert.NotEqual(utc.UtcDateTime.ToOADate(), axis);
    }

    [Fact]
    public void Local_timestamp_is_not_converted_twice()
    {
        // The same instant expressed with the zone's own offset (+03:30).
        var local = new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromMinutes(210));
        var utc = local.ToUniversalTime();

        // Converting the already-local value yields its own clock time —
        // identical to converting the UTC representation. No second shift.
        Assert.Equal(new DateTime(2026, 6, 15, 12, 30, 0), TimestampPolicy.ToWallClock(local, Plus0330));
        Assert.Equal(
            TimestampPolicy.ToAxisValue(utc, Plus0330),
            TimestampPolicy.ToAxisValue(local, Plus0330));
    }

    [Fact]
    public void Storage_round_trip_keeps_the_instant_and_renders_identically()
    {
        // One UTC value and one non-UTC-offset value, as the repositories
        // write them ("O" format) and read them back (InvariantCulture parse).
        foreach (var original in new[]
        {
            new DateTimeOffset(2026, 6, 15, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromMinutes(210)),
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(-5)),
        })
        {
            var stored = TimestampPolicy.FormatForStorage(original);
            var parsed = TimestampPolicy.ParseStored(stored);

            Assert.Equal(original, parsed);            // same instant
            Assert.Equal(original.Offset, parsed.Offset); // offset preserved, not reinterpreted
            Assert.Equal(stored, TimestampPolicy.FormatForStorage(parsed));
            Assert.Equal(
                TimestampPolicy.ToAxisValue(original, Plus0330),
                TimestampPolicy.ToAxisValue(parsed, Plus0330));
        }
    }

    [Fact]
    public void Storage_format_is_the_repository_round_trip_format()
    {
        // The exact format MeasurementWriter/SessionRepository use today:
        // "O" on write, DateTimeOffset.Parse with InvariantCulture on read.
        var t = new DateTimeOffset(2026, 6, 15, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal(t.ToString("O", CultureInfo.InvariantCulture), TimestampPolicy.FormatForStorage(t));
        Assert.Equal(
            DateTimeOffset.Parse(TimestampPolicy.FormatForStorage(t), CultureInfo.InvariantCulture),
            TimestampPolicy.ParseStored(TimestampPolicy.FormatForStorage(t)));
    }

    [Fact]
    public void Dst_spring_forward_renders_the_correct_wall_times()
    {
        // Last Sunday of March 2026 is the 29th; at 02:00 standard (+01:00)
        // clocks jump to 03:00 daylight (+02:00). The 02:xx hour never exists.
        var beforeGap = new DateTimeOffset(2026, 3, 29, 0, 30, 0, TimeSpan.Zero); // 01:30 +01:00
        var afterGap = new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero);  // 03:30 +02:00

        Assert.Equal(new DateTime(2026, 3, 29, 1, 30, 0), TimestampPolicy.ToWallClock(beforeGap, DstZone));
        Assert.Equal(new DateTime(2026, 3, 29, 3, 30, 0), TimestampPolicy.ToWallClock(afterGap, DstZone));
        Assert.Equal(
            new DateTime(2026, 3, 29, 3, 30, 0).ToOADate(),
            TimestampPolicy.ToAxisValue(afterGap, DstZone));
    }

    [Fact]
    public void Dst_fall_back_maps_each_instant_to_its_own_offset()
    {
        // Last Sunday of October 2026 is the 25th; 02:30 occurs twice.
        // 00:30 UTC is the daylight occurrence (+02:00), 01:30 UTC the
        // standard one (+01:00). Both render as 02:30 wall clock — that is
        // correct: they are the two real 02:30s of that night.
        var daylight = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero);
        var standard = new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero);

        Assert.Equal(TimeSpan.FromHours(2), TimeZoneInfo.ConvertTime(daylight, DstZone).Offset);
        Assert.Equal(TimeSpan.FromHours(1), TimeZoneInfo.ConvertTime(standard, DstZone).Offset);
        Assert.Equal(new DateTime(2026, 10, 25, 2, 30, 0), TimestampPolicy.ToWallClock(daylight, DstZone));
        Assert.Equal(new DateTime(2026, 10, 25, 2, 30, 0), TimestampPolicy.ToWallClock(standard, DstZone));
        Assert.NotEqual(daylight, standard); // same wall reading, different instants — instants stay distinct internally
    }

    [Fact]
    public void Historical_timestamp_keeps_its_own_offset_rule()
    {
        // A winter instant read back months later (in summer) must render with
        // the offset in force AT THE INSTANT, not today's offset.
        var winter = new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero); // +01:00 in DstZone
        var summer = new DateTimeOffset(2026, 7, 15, 9, 0, 0, TimeSpan.Zero); // +02:00 in DstZone

        Assert.Equal(new DateTime(2026, 1, 15, 10, 0, 0), TimestampPolicy.ToWallClock(winter, DstZone));
        Assert.Equal(new DateTime(2026, 7, 15, 11, 0, 0), TimestampPolicy.ToWallClock(summer, DstZone));
    }

    [Fact]
    public void Local_overload_agrees_with_datetimeoffset_tolocaltime()
    {
        // ChartView calls the machine-local overload; every other screen calls
        // DateTimeOffset.ToLocalTime(). They must agree in ANY machine zone,
        // which is what makes the axis match the rest of the app (and the
        // Windows clock) without this test depending on the machine's zone.
        foreach (var t in new[]
        {
            new DateTimeOffset(2026, 6, 15, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromMinutes(210)),
        })
        {
            Assert.Equal(t.ToLocalTime().DateTime, TimestampPolicy.ToLocalWallClock(t));
            Assert.Equal(t.ToLocalTime().DateTime.ToOADate(), TimestampPolicy.ToAxisValue(t));
        }
    }
}
