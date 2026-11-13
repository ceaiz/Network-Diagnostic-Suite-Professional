using NetworkDiagnostic.Core.Options;
using Xunit;

namespace UnitTests;

/// <summary>v1.8.0 scheduled diagnostics: due-time arithmetic.</summary>
public sealed class SchedulePlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    private static SchedulingSettings Enabled(int hours = 24, DateTimeOffset? last = null) => new()
    {
        Enabled = true,
        EveryHours = hours,
        LastRunUtc = last
    };

    [Fact]
    public void Disabled_schedule_is_never_due()
    {
        var s = Enabled();
        s.Enabled = false;
        Assert.Null(SchedulePlanner.NextRunUtc(s, Now));
        Assert.False(SchedulePlanner.IsDue(s, Now));
    }

    [Fact]
    public void Null_schedule_is_never_due()
    {
        Assert.Null(SchedulePlanner.NextRunUtc(null, Now));
        Assert.False(SchedulePlanner.IsDue(null, Now));
    }

    [Fact]
    public void Invalid_interval_disables_scheduling()
    {
        Assert.Null(SchedulePlanner.NextRunUtc(Enabled(0), Now));
        Assert.Null(SchedulePlanner.NextRunUtc(Enabled(169), Now));
        Assert.True(SchedulePlanner.IsValidInterval(1));
        Assert.True(SchedulePlanner.IsValidInterval(168));
    }

    [Fact]
    public void Never_run_schedule_is_due_immediately()
    {
        var s = Enabled();
        Assert.Equal(Now, SchedulePlanner.NextRunUtc(s, Now));
        Assert.True(SchedulePlanner.IsDue(s, Now));
    }

    [Fact]
    public void Next_run_is_last_run_plus_interval()
    {
        var s = Enabled(6, Now.AddHours(-2));
        Assert.Equal(Now.AddHours(4), SchedulePlanner.NextRunUtc(s, Now));
        Assert.False(SchedulePlanner.IsDue(s, Now));
    }

    [Fact]
    public void Overdue_schedule_is_due_now_not_in_the_past()
    {
        var s = Enabled(6, Now.AddHours(-30));
        Assert.Equal(Now, SchedulePlanner.NextRunUtc(s, Now));
        Assert.True(SchedulePlanner.IsDue(s, Now));
    }

    [Fact]
    public void Exactly_at_interval_boundary_is_due()
    {
        var s = Enabled(6, Now.AddHours(-6));
        Assert.True(SchedulePlanner.IsDue(s, Now));
    }
}
