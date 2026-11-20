using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.Service;

/// <summary>
/// Service-host copy of the GUI's HistoryTrendAdapter (which lives in the GUI
/// project and cannot be referenced from here): adapts the SQLite
/// <see cref="HistoryTrendRepository"/> to Analytics' trend source interface.
/// </summary>
public sealed class ServiceHistoryTrendAdapter(HistoryTrendRepository repository) : IHistoryTrendSource
{
    public async Task<IReadOnlyList<LatencyTrendPoint>> GetLatencyTrendAsync(
        string target, DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints)
    {
        var points = await repository.GetLatencyTrendAsync(target, fromUtc, toUtc, maxPoints);
        return points.Select(p => new LatencyTrendPoint(p.BucketStartUtc, p.AvgMs, p.MinMs, p.MaxMs, p.SampleCount)).ToList();
    }

    public async Task<IReadOnlyList<UptimeTrendPoint>> GetUptimeTrendAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, double bucketHours)
    {
        var points = await repository.GetUptimeTrendAsync(fromUtc, toUtc, bucketHours);
        return points.Select(p => new UptimeTrendPoint(p.BucketStartUtc, p.UptimePercent, p.SampleCount, p.UpSamples)).ToList();
    }
}
