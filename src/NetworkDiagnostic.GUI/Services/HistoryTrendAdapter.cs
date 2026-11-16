using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Composition-root adapter (v2.0.0): adapts the Infrastructure
/// <see cref="HistoryTrendRepository"/> (SQLite) to the Analytics project's
/// <see cref="IHistoryTrendSource"/> interface. The two trend record shapes are
/// identical in content; only the type names differ, because Analytics
/// deliberately does not reference Infrastructure.
/// </summary>
public sealed class HistoryTrendAdapter(HistoryTrendRepository repository) : IHistoryTrendSource
{
    /// <inheritdoc/>
    public async Task<IReadOnlyList<LatencyTrendPoint>> GetLatencyTrendAsync(
        string target, DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints)
    {
        var points = await repository.GetLatencyTrendAsync(target, fromUtc, toUtc, maxPoints);
        return points.Select(p => new LatencyTrendPoint(p.BucketStartUtc, p.AvgMs, p.MinMs, p.MaxMs, p.SampleCount)).ToList();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<UptimeTrendPoint>> GetUptimeTrendAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, double bucketHours)
    {
        var points = await repository.GetUptimeTrendAsync(fromUtc, toUtc, bucketHours);
        return points.Select(p => new UptimeTrendPoint(p.BucketStartUtc, p.UptimePercent, p.SampleCount, p.UpSamples)).ToList();
    }
}
