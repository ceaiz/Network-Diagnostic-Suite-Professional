using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Reporting;

/// <summary>Availability summary over a set of monitoring samples (v1.9.0).</summary>
public sealed record UptimeSummary(
    int SampleCount,
    DateTimeOffset? FirstSample,
    DateTimeOffset? LastSample,
    double InternetAvailabilityPercent,
    double GatewayAvailabilityPercent,
    double DnsAvailabilityPercent,
    double HttpAvailabilityPercent,
    double? AverageLatencyMs,
    double? AverageLossPercent,
    int OutageCount,
    TimeSpan LongestOutage);

/// <summary>
/// Pure uptime math for the Uptime report and the weekly summary report.
/// An outage is a maximal run of samples with InternetUp == false; its
/// duration runs from the first down sample to the first up sample after it
/// (or to the last sample when the outage is still open at the end).
/// </summary>
public static class UptimeCalculator
{
    public static UptimeSummary Compute(IReadOnlyList<MonitorSampleModel> samples)
    {
        if (samples is null || samples.Count == 0)
            return new UptimeSummary(0, null, null, 0, 0, 0, 0, null, null, 0, TimeSpan.Zero);

        var ordered = samples.OrderBy(s => s.Timestamp).ToList();
        double Percent(Func<MonitorSampleModel, bool> ok) =>
            Math.Round(100.0 * ordered.Count(ok) / ordered.Count, 2);

        var latencies = ordered.Where(s => s.InternetMs is > 0).Select(s => s.InternetMs!.Value).ToList();
        var losses = ordered.Where(s => s.LossPercent is not null).Select(s => s.LossPercent!.Value).ToList();

        var outages = 0;
        var longest = TimeSpan.Zero;
        DateTimeOffset? downSince = null;
        foreach (var sample in ordered)
        {
            if (!sample.InternetUp && downSince is null)
            {
                downSince = sample.Timestamp;
                outages++;
            }
            else if (sample.InternetUp && downSince is not null)
            {
                var duration = sample.Timestamp - downSince.Value;
                if (duration > longest) longest = duration;
                downSince = null;
            }
        }
        if (downSince is not null)
        {
            var duration = ordered[^1].Timestamp - downSince.Value;
            if (duration > longest) longest = duration;
        }

        return new UptimeSummary(
            ordered.Count,
            ordered[0].Timestamp,
            ordered[^1].Timestamp,
            Percent(s => s.InternetUp),
            Percent(s => s.GatewayUp),
            Percent(s => s.DnsOk),
            Percent(s => s.HttpOk),
            latencies.Count > 0 ? Math.Round(latencies.Average(), 1) : null,
            losses.Count > 0 ? Math.Round(losses.Average(), 2) : null,
            outages,
            longest);
    }
}
