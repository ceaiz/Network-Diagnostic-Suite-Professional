using NetworkDiagnostic.Analytics;
using Xunit;

namespace UnitTests;

/// <summary>v2.9.0 (Part B, item 9): the weekly smart summary roll-up
/// is a pure function — window filtering, target/message ranking,
/// baseline and outage rendering are pinned here.</summary>
public sealed class WeeklySummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private static SmartSummaryEvent Ev(string target, string severity, string message, double daysAgo) =>
        new(target, "Latency", severity, message, Now.AddDays(-daysAgo));

    [Fact]
    public void Build_CountsOnlyTheWindow_AndRanksTargets()
    {
        var events = new[]
        {
            Ev("gw", "Warning", "Latency elevated", 1),
            Ev("gw", "Critical", "Latency critical", 2),
            Ev("gw", "Warning", "Latency elevated", 3),
            Ev("dns", "Warning", "DNS slow", 1),
            Ev("old", "Critical", "Ancient", 30) // outside the 7-day window
        };
        var report = WeeklySmartSummary.Build(Now, events, [], []);
        Assert.Equal(4, report.TotalEvents);
        Assert.Equal(1, report.CriticalEvents);
        Assert.Equal("gw", report.TopTargets[0].Target);
        Assert.Equal(3, report.TopTargets[0].EventCount);
        Assert.Equal(1, report.TopTargets[0].CriticalCount);
        Assert.Equal(("Latency elevated", 2), report.TopMessages[0]);
        Assert.DoesNotContain(report.TopTargets, t => t.Target == "old");
    }

    [Fact]
    public void Render_IncludesBaselinesAndOutages()
    {
        var stats = new BaselineStats("gw", BaselineMetric.LatencyMs,
            Mean: 12, StdDev: 2, P95: 20, SampleCount: 120,
            Now.AddDays(-7), Now, IsSufficient: true);
        var baseline = new TargetBaseline("gw",
            new Dictionary<BaselineMetric, BaselineStats> { [BaselineMetric.LatencyMs] = stats },
            Now.AddDays(-7), Now);
        var outage = new OutageInterval(Now.AddDays(-2), Now.AddDays(-2).AddMinutes(15));
        var report = WeeklySmartSummary.Build(Now, [], [baseline], [outage]);
        var text = report.RenderText();
        Assert.Contains("gw LatencyMs: mean 12.0, p95 20.0 (120 samples)", text);
        Assert.Contains("Outages recorded: 1", text);
        Assert.Contains("for 15 min", text);
        Assert.Contains("No notable events were recorded this week.", text);
    }

    [Fact]
    public void Render_WithNoBaselines_SaysSoPlainly()
    {
        var report = WeeklySmartSummary.Build(Now, [], [], []);
        Assert.Contains("not enough history yet", report.RenderText());
    }
}
