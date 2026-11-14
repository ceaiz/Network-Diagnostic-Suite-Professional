using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Reporting;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.9.0 uptime math: availability percentages, outage counting and
/// longest-outage duration (including an outage still open at the end).</summary>
public sealed class UptimeCalculatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static MonitorSampleModel S(int minute, bool internetUp, double? ms = 50, double? loss = 0) =>
        new(T0.AddMinutes(minute), 5, internetUp ? ms : null, internetUp ? loss : 100, 2, 10, 20,
            true, internetUp, true, true);

    [Fact]
    public void Empty_samples_yield_zero_summary()
    {
        var summary = UptimeCalculator.Compute([]);
        Assert.Equal(0, summary.SampleCount);
        Assert.Equal(0, summary.OutageCount);
        Assert.Null(summary.FirstSample);
    }

    [Fact]
    public void Availability_and_outages_are_computed()
    {
        // 10 samples: down at minutes 3,4 (one outage, recovered at 5) and 8,9 (open at end).
        var samples = new List<MonitorSampleModel>();
        for (var i = 0; i < 10; i++)
            samples.Add(S(i, i is not (3 or 4 or 8 or 9)));
        var summary = UptimeCalculator.Compute(samples);
        Assert.Equal(10, summary.SampleCount);
        Assert.Equal(60, summary.InternetAvailabilityPercent);
        Assert.Equal(100, summary.GatewayAvailabilityPercent);
        Assert.Equal(2, summary.OutageCount);
        // First outage: 03:00 down -> 05:00 up = 2 minutes. Open outage: 08:00 -> 09:00 = 1 minute.
        Assert.Equal(TimeSpan.FromMinutes(2), summary.LongestOutage);
        Assert.Equal(50, summary.AverageLatencyMs);
    }

    [Fact]
    public void Unordered_samples_are_sorted_before_computing()
    {
        var samples = new List<MonitorSampleModel> { S(2, true), S(0, false), S(1, true) };
        var summary = UptimeCalculator.Compute(samples);
        Assert.Equal(1, summary.OutageCount);
        Assert.Equal(T0, summary.FirstSample);
        Assert.Equal(TimeSpan.FromMinutes(1), summary.LongestOutage);
    }
}
