using System.Globalization;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Infrastructure.Database;

namespace NetworkDiagnostic.Infrastructure.Repositories;

/// <summary>
/// Learned-baseline source (v2.6.0, Phase 2): computes per-target rolling
/// baselines with a small number of AGGREGATE SQL queries — each returns
/// count / sum / sum-of-squares per (target, metric), from which
/// <see cref="BaselineCalculator.FromMoments"/> derives mean, σ and the p95
/// approximation. Raw samples are never loaded. Sources:
///  - <c>ping_results</c> grouped by its real target (latency avg_ms, jitter, loss);
///  - <c>monitor_samples</c> under the engine's pseudo-targets "internet"
///    (internet_ms / jitter / loss / dns_ms) and "gateway" (gateway_ms) — the
///    same names <c>MonitoringEngine</c> uses when it feeds the anomaly detector;
///  - <c>speedtest_results</c> grouped by server (download/upload throughput);
///  - <c>bandwidth_results</c> grouped by endpoint (download/upload throughput).
/// Baselines are computed on demand and cached by
/// <see cref="CachedBaselineProvider"/>; nothing is persisted, because the
/// aggregates are cheap and a persisted copy would go stale silently.
/// </summary>
public sealed class BaselineRepository : IBaselineSource
{
    private readonly IDatabase _db;

    public BaselineRepository(IDatabase db) => _db = db;

    public async Task<IReadOnlyList<TargetBaseline>> GetBaselinesAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, int minSamples, CancellationToken ct = default)
    {
        var stats = new List<BaselineStats>();
        await AddPingStatsAsync(stats, fromUtc, toUtc, minSamples, ct);
        await AddMonitorStatsAsync(stats, fromUtc, toUtc, minSamples, ct);
        await AddSpeedTestStatsAsync(stats, fromUtc, toUtc, minSamples, ct);
        await AddBandwidthStatsAsync(stats, fromUtc, toUtc, minSamples, ct);
        return BaselineCalculator.GroupByTarget(stats);
    }

    private async Task AddPingStatsAsync(List<BaselineStats> stats, DateTimeOffset from, DateTimeOffset to,
        int minSamples, CancellationToken ct)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT target,
                   COUNT(avg_ms), SUM(avg_ms), SUM(avg_ms*avg_ms),
                   COUNT(jitter_ms), SUM(jitter_ms), SUM(jitter_ms*jitter_ms),
                   COUNT(loss_percent), SUM(loss_percent), SUM(loss_percent*loss_percent)
            FROM ping_results
            WHERE created_at>=$from AND created_at<$to
            GROUP BY target
            """;
        cmd.Parameters.AddWithValue("$from", from.ToString("O"));
        cmd.Parameters.AddWithValue("$to", to.ToString("O"));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var target = r.GetString(0);
            AddMoments(stats, r, 1, target, BaselineMetric.LatencyMs, from, to, minSamples);
            AddMoments(stats, r, 4, target, BaselineMetric.JitterMs, from, to, minSamples);
            AddMoments(stats, r, 7, target, BaselineMetric.PacketLossPercent, from, to, minSamples);
        }
    }

    private async Task AddMonitorStatsAsync(List<BaselineStats> stats, DateTimeOffset from, DateTimeOffset to,
        int minSamples, CancellationToken ct)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(internet_ms), SUM(internet_ms), SUM(internet_ms*internet_ms),
                   COUNT(jitter_ms), SUM(jitter_ms), SUM(jitter_ms*jitter_ms),
                   COUNT(loss_percent), SUM(loss_percent), SUM(loss_percent*loss_percent),
                   COUNT(dns_ms), SUM(dns_ms), SUM(dns_ms*dns_ms),
                   COUNT(gateway_ms), SUM(gateway_ms), SUM(gateway_ms*gateway_ms)
            FROM monitor_samples
            WHERE timestamp>=$from AND timestamp<$to
            """;
        cmd.Parameters.AddWithValue("$from", from.ToString("O"));
        cmd.Parameters.AddWithValue("$to", to.ToString("O"));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return;
        AddMoments(stats, r, 0, "internet", BaselineMetric.LatencyMs, from, to, minSamples);
        AddMoments(stats, r, 3, "internet", BaselineMetric.JitterMs, from, to, minSamples);
        AddMoments(stats, r, 6, "internet", BaselineMetric.PacketLossPercent, from, to, minSamples);
        AddMoments(stats, r, 9, "internet", BaselineMetric.DnsMs, from, to, minSamples);
        AddMoments(stats, r, 12, "gateway", BaselineMetric.LatencyMs, from, to, minSamples);
    }

    private async Task AddSpeedTestStatsAsync(List<BaselineStats> stats, DateTimeOffset from, DateTimeOffset to,
        int minSamples, CancellationToken ct)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(server_url,'speedtest'),
                   COUNT(download_mbps), SUM(download_mbps), SUM(download_mbps*download_mbps),
                   COUNT(upload_mbps), SUM(upload_mbps), SUM(upload_mbps*upload_mbps)
            FROM speedtest_results
            WHERE timestamp_utc>=$from AND timestamp_utc<$to
            GROUP BY COALESCE(server_url,'speedtest')
            """;
        cmd.Parameters.AddWithValue("$from", from.ToString("O"));
        cmd.Parameters.AddWithValue("$to", to.ToString("O"));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var target = r.GetString(0);
            AddMoments(stats, r, 1, target, BaselineMetric.ThroughputDownloadMbps, from, to, minSamples);
            AddMoments(stats, r, 4, target, BaselineMetric.ThroughputUploadMbps, from, to, minSamples);
        }
    }

    private async Task AddBandwidthStatsAsync(List<BaselineStats> stats, DateTimeOffset from, DateTimeOffset to,
        int minSamples, CancellationToken ct)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT endpoint,
                   COUNT(download_mbps), SUM(download_mbps), SUM(download_mbps*download_mbps),
                   COUNT(upload_mbps), SUM(upload_mbps), SUM(upload_mbps*upload_mbps)
            FROM bandwidth_results
            WHERE created_at>=$from AND created_at<$to AND endpoint IS NOT NULL
            GROUP BY endpoint
            """;
        cmd.Parameters.AddWithValue("$from", from.ToString("O"));
        cmd.Parameters.AddWithValue("$to", to.ToString("O"));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var target = r.GetString(0);
            AddMoments(stats, r, 1, target, BaselineMetric.ThroughputDownloadMbps, from, to, minSamples);
            AddMoments(stats, r, 4, target, BaselineMetric.ThroughputUploadMbps, from, to, minSamples);
        }
    }

    /// <summary>Reads one (count, sum, sum-of-squares) triple starting at column
    /// <paramref name="firstColumn"/> and appends the derived stats when count &gt; 0.</summary>
    private static void AddMoments(List<BaselineStats> stats, Microsoft.Data.Sqlite.SqliteDataReader r,
        int firstColumn, string target, BaselineMetric metric, DateTimeOffset from, DateTimeOffset to, int minSamples)
    {
        var count = (int)r.GetInt64(firstColumn);
        if (count <= 0) return;
        var sum = r.IsDBNull(firstColumn + 1) ? 0 : r.GetDouble(firstColumn + 1);
        var sumOfSquares = r.IsDBNull(firstColumn + 2) ? 0 : r.GetDouble(firstColumn + 2);
        stats.Add(BaselineCalculator.FromMoments(target, metric, count, sum, sumOfSquares, from, to, minSamples));
    }
}

/// <summary>
/// History Q&amp;A read source (v2.6.0, Phase 2). Outages are derived from
/// <c>monitor_samples.internet_up</c> TRANSITIONS via a window function
/// (LAG), so the rows crossing the wire are bounded by the number of
/// up/down flips in the window — never by the number of samples. An outage
/// still open at the window end (or when monitoring stopped) is returned
/// with a null end. When the last sample BEFORE the window was already down,
/// the interval is clamped to the window start (its true start is outside
/// the asked window). Samples from different sessions are merged by
/// timestamp: monitoring is a single stream in practice, and session
/// boundaries inside an outage do not split it.
/// </summary>
public sealed class HistoryQueryRepository : IHistoryQuerySource
{
    private readonly IDatabase _db;

    public HistoryQueryRepository(IDatabase db) => _db = db;

    public async Task<IReadOnlyList<OutageInterval>> GetOutagesAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var intervals = new List<OutageInterval>();
        await using var c = _db.OpenConnection();

        bool? stateBefore = null;
        await using (var before = c.CreateCommand())
        {
            before.CommandText = """
                SELECT internet_up FROM monitor_samples
                WHERE timestamp<$from ORDER BY timestamp DESC, id DESC LIMIT 1
                """;
            before.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
            var value = await before.ExecuteScalarAsync(ct);
            if (value is not null and not DBNull) stateBefore = Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0;
        }

        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT timestamp, internet_up FROM (
                SELECT timestamp, internet_up,
                       LAG(internet_up) OVER (ORDER BY timestamp, id) AS prev
                FROM monitor_samples
                WHERE timestamp>=$from AND timestamp<$to
            )
            WHERE prev IS NULL OR internet_up<>prev
            ORDER BY timestamp
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
        DateTimeOffset? openSince = stateBefore == false ? fromUtc : null;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var ts = DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture);
            var up = r.GetInt64(1) != 0;
            if (!up && openSince is null) openSince = ts;
            else if (up && openSince is { } start)
            {
                intervals.Add(new OutageInterval(start, ts));
                openSince = null;
            }
        }
        if (openSince is { } pending) intervals.Add(new OutageInterval(pending, null));
        return intervals;
    }

    public async Task<LatencyExtreme?> GetWorstLatencyAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        LatencyExtreme? worst = null;
        await using var c = _db.OpenConnection();
        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                SELECT internet_ms, timestamp FROM monitor_samples
                WHERE timestamp>=$from AND timestamp<$to AND internet_ms IS NOT NULL
                ORDER BY internet_ms DESC LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                worst = new LatencyExtreme(r.GetDouble(0),
                    DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture), "monitor:internet");
        }
        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                SELECT avg_ms, created_at, target FROM ping_results
                WHERE created_at>=$from AND created_at<$to AND avg_ms IS NOT NULL
                ORDER BY avg_ms DESC LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct) && (worst is null || r.GetDouble(0) > worst.ValueMs))
                worst = new LatencyExtreme(r.GetDouble(0),
                    DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture), "ping:" + r.GetString(2));
        }
        return worst;
    }
}
