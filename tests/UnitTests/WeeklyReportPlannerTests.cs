using NetworkDiagnostic.Core.Options;
using Xunit;

namespace UnitTests;

/// <summary>v1.9.0 weekly report planner: due-day/time logic and the
/// once-per-ISO-week guard.</summary>
public sealed class WeeklyReportPlannerTests
{
    // 2026-11-16 is a Monday.
    private static DateTimeOffset Monday(int hour, int minute = 0) =>
        new(2026, 11, 16, hour, minute, 0, TimeSpan.FromHours(3.5));

    private static WeeklyReportSettings Settings(string? lastKey = null) => new()
    {
        Enabled = true, Day = "Monday", Time = "08:00", LastSentWeekKey = lastKey
    };

    [Fact]
    public void Due_on_the_day_after_the_time()
    {
        Assert.True(WeeklyReportPlanner.IsDue(Settings(), Monday(9)));
        Assert.False(WeeklyReportPlanner.IsDue(Settings(), Monday(7)));
    }

    [Fact]
    public void Not_due_twice_in_the_same_week()
    {
        var key = WeeklyReportPlanner.WeekKey(Monday(9));
        Assert.False(WeeklyReportPlanner.IsDue(Settings(key), Monday(10)));
        // The following Monday is a new ISO week.
        Assert.True(WeeklyReportPlanner.IsDue(Settings(key), Monday(9).AddDays(7)));
    }

    [Fact]
    public void Missed_day_is_sent_late_once()
    {
        // Wednesday with nothing sent this week: the Monday report goes out late.
        Assert.True(WeeklyReportPlanner.IsDue(Settings(), Monday(9).AddDays(2)));
    }

    [Fact]
    public void Disabled_is_never_due()
    {
        var settings = Settings();
        settings.Enabled = false;
        Assert.False(WeeklyReportPlanner.IsDue(settings, Monday(9)));
        Assert.False(WeeklyReportPlanner.IsDue(null, Monday(9)));
    }

    [Fact]
    public void Invalid_day_and_time_fall_back()
    {
        var settings = new WeeklyReportSettings { Enabled = true, Day = "Funday", Time = "99:99" };
        Assert.Equal(DayOfWeek.Monday, WeeklyReportPlanner.ParseDay(settings.Day));
        Assert.Equal(new TimeSpan(8, 0, 0), WeeklyReportPlanner.ParseTime(settings.Time));
        Assert.True(WeeklyReportPlanner.IsDue(settings, Monday(9)));
    }
}
