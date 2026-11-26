using System.Globalization;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Infrastructure.Database;

namespace NetworkDiagnostic.Infrastructure.Repositories;

/// <summary>
/// SQLite store for per-target multi-target latency samples (v2.8.0, item 6
/// follow-through), backing <see cref="IMultiTargetSampleStore"/>. The
/// multi-target monitor writes one row per completed probe; the desktop
/// overlay chart, the grid sparklines and the web dashboard's multi-target
/// section all read back through <see cref="QueryAsync"/> — one query path,
/// so what persists is exactly what renders.
/// </summary>
public sealed class MultiTargetSampleRepository : IMultiTargetSampleStore
{
    private readonly IDatabase _db;

    public MultiTargetSampleRepository(IDatabase db) => _db = db;

    public async Task RecordAsync(string name, string host, DateTimeOffset timestamp, double? latencyMs, bool reachable)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO multi_target_samples(target_name, host, timestamp, latency_ms, reachable) " +
                          "VALUES($n, $h, $ts, $lat, $r)";
        cmd.Parameters.AddWithValue("$n", name ?? "");
        cmd.Parameters.AddWithValue("$h", host ?? "");
        cmd.Parameters.AddWithValue("$ts", timestamp.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$lat", latencyMs.HasValue ? (object)latencyMs.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$r", reachable ? 1 : 0);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<MultiTargetSampleSeries>> QueryAsync(DateTimeOffset? from, int maxPointsPerTarget = 2000)
    {
        var byTarget = new Dictionary<(string Name, string Host), List<MultiTargetSamplePoint>>();
        var order = new List<(string Name, string Host)>();
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        // Read newest-first per target so the per-target cap keeps the MOST
        // RECENT points, then reverse each group back to oldest-first.
        cmd.CommandText = "SELECT target_name, host, timestamp, latency_ms, reachable FROM multi_target_samples " +
                          "WHERE ($from IS NULL OR timestamp >= $from) ORDER BY target_name, host, timestamp DESC";
        cmd.Parameters.AddWithValue("$from",
            from.HasValue ? (object)from.Value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var key = (r.GetString(0), r.GetString(1));
            if (!byTarget.TryGetValue(key, out var points))
            {
                points = [];
                byTarget[key] = points;
                order.Add(key);
            }
            if (points.Count >= Math.Max(1, maxPointsPerTarget)) continue;
            points.Add(new MultiTargetSamplePoint(
                DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture),
                r.IsDBNull(3) ? null : r.GetDouble(3),
                r.GetInt32(4) != 0));
        }
        var result = new List<MultiTargetSampleSeries>(order.Count);
        foreach (var key in order)
        {
            var points = byTarget[key];
            points.Reverse();
            result.Add(new MultiTargetSampleSeries(key.Name, key.Host, points));
        }
        return result;
    }

    /// <summary>Rows deleted per batch by <see cref="DeleteOlderThanAsync"/>.</summary>
    public const int DeleteBatchSize = 500;

    /// <summary>Age purge for multi-target samples, mirroring
    /// EventRepository.DeleteOlderThanAsync's bounded batches, so a future
    /// retention pass can include this table without new plumbing.</summary>
    public async Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff)
    {
        var total = 0;
        await using var c = _db.OpenConnection();
        while (true)
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM multi_target_samples WHERE id IN " +
                "(SELECT id FROM multi_target_samples WHERE timestamp < $c ORDER BY id LIMIT $n)";
            cmd.Parameters.AddWithValue("$c", cutoff.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$n", DeleteBatchSize);
            var removed = await cmd.ExecuteNonQueryAsync();
            total += removed;
            if (removed < DeleteBatchSize) return total;
        }
    }
}
