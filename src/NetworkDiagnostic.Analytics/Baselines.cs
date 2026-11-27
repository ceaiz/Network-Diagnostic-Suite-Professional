namespace NetworkDiagnostic.Analytics;

/// <summary>The metrics a per-target baseline can describe (v2.6.0, Phase 2 — "smart brain").</summary>
public enum BaselineMetric
{
    LatencyMs,
    JitterMs,
    PacketLossPercent,
    DnsMs,
    ThroughputDownloadMbps,
    ThroughputUploadMbps
}

/// <summary>
/// Learned statistics for one metric of one target over one window: the mean,
/// the (population) standard deviation, a p95 estimate and the sample count
/// the numbers rest on. <see cref="IsSufficient"/> is the cold-start guard:
/// below <see cref="BaselineOptions.MinSamples"/> samples the baseline is
/// reported for display but must never drive an anomaly claim.
/// <see cref="P95"/> is exact when the stats were built from raw values
/// (<see cref="BaselineCalculator.FromValues"/>) and a normal approximation
/// (mean + 1.645·σ) when built from SQL moments
/// (<see cref="BaselineCalculator.FromMoments"/>) — computing an exact
/// percentile would require loading every raw sample, which the design
/// deliberately avoids.
/// </summary>
public sealed record BaselineStats(
    string Target, BaselineMetric Metric, double Mean, double StdDev, double P95,
    int SampleCount, DateTimeOffset WindowStart, DateTimeOffset WindowEnd, bool IsSufficient)
{
    /// <summary>Upper deviation threshold: mean + k·σ (the anomaly rule documented on <see cref="AnomalyDetector"/>).</summary>
    public double UpperThreshold(double sigmaK) => Mean + (sigmaK * StdDev);

    /// <summary>Lower deviation threshold: mean − k·σ, floored at zero (metrics here are non-negative).</summary>
    public double LowerThreshold(double sigmaK) => Math.Max(0, Mean - (sigmaK * StdDev));
}

/// <summary>All learned metric baselines for one target.</summary>
public sealed record TargetBaseline(
    string Target, IReadOnlyDictionary<BaselineMetric, BaselineStats> Metrics,
    DateTimeOffset WindowStart, DateTimeOffset WindowEnd)
{
    public BaselineStats? Get(BaselineMetric metric) =>
        Metrics.TryGetValue(metric, out var stats) ? stats : null;

    /// <summary>True when at least one metric has enough history to be trusted.</summary>
    public bool HasSufficientData => Metrics.Values.Any(m => m.IsSufficient);
}

/// <summary>Baseline learning configuration. Defaults: a 7-day window and a
/// 30-sample minimum before any metric is considered learned.</summary>
public sealed record BaselineOptions
{
    public int WindowDays { get; init; } = 7;
    public int MinSamples { get; init; } = 30;
    /// <summary>How long <see cref="CachedBaselineProvider"/> reuses a learned snapshot.</summary>
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromMinutes(15);
}

/// <summary>Pure baseline math, shared by the SQL-moment repository path and by tests/fixtures.</summary>
public static class BaselineCalculator
{
    /// <summary>
    /// Builds stats from aggregate moments (count, sum, sum of squares) — the
    /// shape a SQL <c>COUNT/AVG/SUM(x*x)</c> query returns, so learning never
    /// loads raw samples. Variance uses E[x²] − E[x]², clamped at zero against
    /// floating-point noise. P95 is the normal approximation mean + 1.645·σ.
    /// </summary>
    public static BaselineStats FromMoments(string target, BaselineMetric metric, int count,
        double sum, double sumOfSquares, DateTimeOffset windowStart, DateTimeOffset windowEnd,
        int minSamples = 30)
    {
        if (count <= 0)
            return new BaselineStats(target, metric, 0, 0, 0, 0, windowStart, windowEnd, false);
        var mean = sum / count;
        var variance = Math.Max(0, (sumOfSquares / count) - (mean * mean));
        var stdDev = Math.Sqrt(variance);
        return new BaselineStats(target, metric, mean, stdDev, mean + (1.645 * stdDev),
            count, windowStart, windowEnd, count >= Math.Max(1, minSamples));
    }

    /// <summary>Builds stats from raw values with an exact nearest-rank p95.
    /// Used for in-memory fixtures/tests; the production path uses <see cref="FromMoments"/>.</summary>
    public static BaselineStats FromValues(string target, BaselineMetric metric, IReadOnlyList<double> values,
        DateTimeOffset windowStart, DateTimeOffset windowEnd, int minSamples = 30)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
            return new BaselineStats(target, metric, 0, 0, 0, 0, windowStart, windowEnd, false);
        double sum = 0, sumOfSquares = 0;
        foreach (var value in values)
        {
            sum += value;
            sumOfSquares += value * value;
        }
        var stats = FromMoments(target, metric, values.Count, sum, sumOfSquares, windowStart, windowEnd, minSamples);
        var sorted = values.Order().ToArray();
        var rank = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
        return stats with { P95 = sorted[Math.Clamp(rank, 0, sorted.Length - 1)] };
    }

    /// <summary>Groups per-metric stats into one <see cref="TargetBaseline"/> per target.</summary>
    public static IReadOnlyList<TargetBaseline> GroupByTarget(IEnumerable<BaselineStats> stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        return stats
            .GroupBy(s => s.Target, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TargetBaseline(g.Key,
                // Two sources can report the same target+metric (e.g. speed-test
                // and bandwidth tables sharing an endpoint): keep the better-sampled one.
                g.GroupBy(s => s.Metric).ToDictionary(p => p.Key, p => p.MaxBy(s => s.SampleCount)!),
                g.Min(s => s.WindowStart), g.Max(s => s.WindowEnd)))
            .ToArray();
    }
}

/// <summary>
/// Source of learned baselines over an explicit window. The Infrastructure
/// implementation (<c>BaselineRepository</c>) answers with a handful of
/// aggregate SQL queries (count/mean/sum-of-squares per target+metric), never
/// by streaming raw history into memory.
/// </summary>
public interface IBaselineSource
{
    Task<IReadOnlyList<TargetBaseline>> GetBaselinesAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, int minSamples, CancellationToken ct = default);
}

/// <summary>Runtime lookup of one target's current baseline, used by the monitoring layer.</summary>
public interface IBaselineProvider
{
    Task<TargetBaseline?> GetBaselineAsync(string target, CancellationToken ct = default);
}

/// <summary>
/// Caching <see cref="IBaselineProvider"/> over an <see cref="IBaselineSource"/>:
/// learns the rolling window (default 7 days, ending at the injected clock)
/// once, then reuses the snapshot for <see cref="BaselineOptions.RefreshInterval"/>
/// before re-learning. Thread-safe; a failed refresh keeps the last good
/// snapshot rather than dropping anomaly detection on a transient DB error.
/// The clock is injectable so tests are deterministic.
/// </summary>
public sealed class CachedBaselineProvider : IBaselineProvider
{
    private readonly IBaselineSource _source;
    private readonly BaselineOptions _options;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _sync = new();
    private IReadOnlyDictionary<string, TargetBaseline>? _cache;
    private DateTimeOffset _learnedAt;
    /// <summary>v2.9.0 (Part C, finding 11): the last FAILED learn
    /// attempt. A failure used to leave _learnedAt untouched, so the
    /// very next lookup retried the full multi-query learn — during a
    /// database outage the engines call this per sample/per target,
    /// turning a 1–5 s cadence into a continuous stream of failing SQL.</summary>
    private DateTimeOffset _lastFailureAt = DateTimeOffset.MinValue;

    public CachedBaselineProvider(IBaselineSource source, BaselineOptions? options = null,
        Func<DateTimeOffset>? clock = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _options = options ?? new BaselineOptions();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<TargetBaseline?> GetBaselineAsync(string target, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var snapshot = await GetSnapshotAsync(ct).ConfigureAwait(false);
        return snapshot is not null && snapshot.TryGetValue(target.Trim(), out var baseline) ? baseline : null;
    }

    /// <summary>The full cached snapshot (target name → baseline), learning/refreshing as needed.</summary>
    public async Task<IReadOnlyDictionary<string, TargetBaseline>?> GetSnapshotAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_cache is not null && _clock() - _learnedAt < _options.RefreshInterval)
                return _cache;
            // Finding 11: failure backoff — after a failed learn, serve
            // the stale snapshot for one refresh interval before retrying.
            if (_clock() - _lastFailureAt < _options.RefreshInterval)
                return _cache;
        }
        var now = _clock();
        IReadOnlyList<TargetBaseline> learned;
        try
        {
            learned = await _source.GetBaselinesAsync(
                now.AddDays(-Math.Max(1, _options.WindowDays)), now, _options.MinSamples, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            // Keep serving the last good snapshot (possibly null on cold start).
            lock (_sync) { _lastFailureAt = _clock(); return _cache; }
        }
        var map = learned.ToDictionary(b => b.Target, StringComparer.OrdinalIgnoreCase);
        lock (_sync)
        {
            _cache = map;
            _learnedAt = now;
        }
        return map;
    }

}
