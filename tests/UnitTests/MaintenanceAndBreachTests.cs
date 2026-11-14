using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>v1.9.0: maintenance-window suppression and current-breach evaluation.</summary>
public sealed class MaintenanceAndBreachTests
{
    private static DateTimeOffset At(DayOfWeek day, int hour, int minute = 0)
    {
        // 2026-11-16 is a Monday; walk forward to the requested weekday.
        var date = new DateTime(2026, 11, 16, hour, minute, 0);
        while (date.DayOfWeek != day) date = date.AddDays(1);
        return new DateTimeOffset(date, TimeSpan.Zero);
    }

    [Fact]
    public void Same_day_window_suppresses_inside_only()
    {
        var windows = new List<MaintenanceWindow> { new() { Start = "09:00", End = "17:00" } };
        Assert.True(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Wednesday, 10), windows));
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Wednesday, 8), windows));
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Wednesday, 17), windows));
    }

    [Fact]
    public void Overnight_window_wraps_and_belongs_to_start_day()
    {
        var windows = new List<MaintenanceWindow> { new() { Start = "22:00", End = "06:00", Days = ["Fri"] } };
        Assert.True(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Friday, 23), windows));
        Assert.True(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Saturday, 3), windows)); // started Friday
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Saturday, 23), windows));
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Friday, 12), windows));
    }

    [Fact]
    public void Malformed_windows_never_suppress()
    {
        var windows = new List<MaintenanceWindow>
        {
            new() { Start = "x", End = "06:00" },
            new() { Start = "10:00", End = "10:00" },
            new() { Start = "25:00", End = "26:00" }
        };
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Monday, 12), windows));
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Monday, 12), null));
        Assert.False(MaintenanceSchedule.IsSuppressed(At(DayOfWeek.Monday, 12), []));
    }

    private static MonitorSampleModel Sample(double? internetMs, double? loss, double? jitter,
        bool gatewayUp = true, bool internetUp = true, bool dnsOk = true) =>
        new(DateTimeOffset.UtcNow, 5, internetMs, loss, jitter, 10, 20, gatewayUp, internetUp, dnsOk, true);

    [Fact]
    public void CurrentBreaches_reports_active_conditions_only()
    {
        var breaches = AlertRules.CurrentBreaches(Sample(300, 0.5, 5), 150, 2, 30);
        Assert.Single(breaches);
        Assert.True(breaches.ContainsKey("Latency|internet"));

        var none = AlertRules.CurrentBreaches(Sample(50, 0.5, 5), 150, 2, 30);
        Assert.Empty(none);

        var down = AlertRules.CurrentBreaches(Sample(null, null, null, gatewayUp: false, internetUp: false, dnsOk: false), 150, 2, 30);
        Assert.Equal(2, down.Count); // gateway + connectivity; DNS is excluded by design
    }
}
