using System.Globalization;
using System.Text.Json;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;

namespace NetworkDiagnostic.Infrastructure.Repositories;

/// <summary>One persisted speed-test run (table <c>speedtest_results</c>, migration v3).</summary>
public sealed record SpeedTestResult(
    long Id, DateTimeOffset TimestampUtc, double? DownloadMbps, double? UploadMbps,
    double? LatencyMs, string? ServerUrl, string? Error);

/// <summary>One downsampled latency bucket: statistics over the <c>avg_ms</c> values of the
/// ping results whose <c>created_at</c> falls inside the bucket.</summary>
public sealed record TrendPoint(
    DateTimeOffset BucketStartUtc, double? AvgMs, double? MinMs, double? MaxMs, int SampleCount);

/// <summary>One uptime bucket. A ping result counts as "up" when it received at least one reply
/// (<c>loss_percent &lt; 100</c>) — the ping-table analogue of <c>MonitorSampleModel.InternetUp</c>,
/// which is what Reporting's <c>UptimeCalculator</c> percentages are computed from.</summary>
public sealed record UptimePoint(
    DateTimeOffset BucketStartUtc, double UptimePercent, int SampleCount, int UpSamples);

/// <summary>
/// History trend queries over the SQLite store (v2.0.0): persisted speed tests, downsampled
/// latency/uptime trends over <c>ping_results</c>, and import of the app's exported JSON
/// session files. There is no pre-SQLite history format in this codebase — history has always
/// lived in SQLite — so the "legacy" import target is the JSON session export produced by
/// <see cref="SessionRepository.ExportSessionAsync"/> (a serialized <see cref="SessionDetail"/>).
/// </summary>
public sealed class HistoryTrendRepository
{
    /// <summary>Hard cap on trend buckets returned by any single query, whatever the caller asks for.</summary>
    public const int MaxTrendPoints = 1000;

    /// <summary>Hard cap on speed-test rows returned by a single query.</summary>
    public const int MaxSpeedTestRows = 5000;

    private const string ImportMarkerPrefix = "history-import:";

    private readonly IDatabase _db;
    private readonly AppDiagnosticsLog? _diagnostics;

    public HistoryTrendRepository(IDatabase db, AppDiagnosticsLog? diagnostics = null)
    {
        _db = db;
        _diagnostics = diagnostics;
    }

    // ── Speed tests ──────────────────────────────────────────────────────────

    /// <summary>Records one speed-test run and returns its row id.</summary>
    public async Task<long> RecordSpeedTestAsync(DateTimeOffset timestampUtc, double? downloadMbps,
        double? uploadMbps, double? latencyMs, string? serverUrl, string? error)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO speedtest_results(timestamp_utc,download_mbps,upload_mbps,latency_ms,server_url,error)
            VALUES($ts,$d,$u,$l,$server,$err); SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$ts", timestampUtc.ToString("O"));
        SessionRepository.AddNullable(cmd, "$d", downloadMbps);
        SessionRepository.AddNullable(cmd, "$u", uploadMbps);
        SessionRepository.AddNullable(cmd, "$l", latencyMs);
        cmd.Parameters.AddWithValue("$server", (object?)serverUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$err", (object?)error ?? DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    /// <summary>Speed tests in the window, newest first.</summary>
    public async Task<IReadOnlyList<SpeedTestResult>> GetSpeedTestsAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, int limit = 1000)
    {
        var results = new List<SpeedTestResult>();
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id,timestamp_utc,download_mbps,upload_mbps,latency_ms,server_url,error
            FROM speedtest_results WHERE timestamp_utc>=$from AND timestamp_utc<$to
            ORDER BY timestamp_utc DESC, id DESC LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, MaxSpeedTestRows));
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            results.Add(new SpeedTestResult(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture),
                r.IsDBNull(2) ? null : r.GetDouble(2), r.IsDBNull(3) ? null : r.GetDouble(3),
                r.IsDBNull(4) ? null : r.GetDouble(4), r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6)));
        return results;
    }

    // ── Trends ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Latency trend for one target (all targets when <paramref name="target"/> is null/empty):
    /// <c>ping_results.avg_ms</c> averaged into at most <paramref name="maxPoints"/> equal-width
    /// buckets spanning the window. Bucketing is done in SQL (<c>GROUP BY</c> over a bucket index
    /// derived from the row timestamp) rather than in memory, so the number of rows crossing the
    /// wire is bounded by the bucket count — never by the number of stored ping results — and the
    /// result is additionally capped at <see cref="MaxTrendPoints"/> buckets. Buckets with no
    /// samples are omitted.
    /// </summary>
    public async Task<IReadOnlyList<TrendPoint>> GetLatencyTrendAsync(
        string? target, DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints)
    {
        var points = new List<TrendPoint>();
        if (toUtc <= fromUtc) return points;
        var buckets = Math.Clamp(maxPoints, 1, MaxTrendPoints);
        var widthSeconds = Math.Max(1L, (long)Math.Ceiling((toUtc - fromUtc).TotalSeconds / buckets));
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT MAX(0, CAST((CAST(strftime('%s', created_at) AS INTEGER) - $fromEpoch) / $width AS INTEGER)) AS bucket,
                   AVG(avg_ms), MIN(avg_ms), MAX(avg_ms), COUNT(*)
            FROM ping_results
            WHERE created_at>=$from AND created_at<$to AND avg_ms IS NOT NULL
              AND ($target IS NULL OR target=$target)
            GROUP BY bucket ORDER BY bucket LIMIT $cap
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$fromEpoch", fromUtc.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$width", widthSeconds);
        cmd.Parameters.AddWithValue("$target", string.IsNullOrEmpty(target) ? DBNull.Value : target);
        cmd.Parameters.AddWithValue("$cap", MaxTrendPoints);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            points.Add(new TrendPoint(fromUtc.AddSeconds(r.GetInt64(0) * widthSeconds),
                r.IsDBNull(1) ? null : r.GetDouble(1), r.IsDBNull(2) ? null : r.GetDouble(2),
                r.IsDBNull(3) ? null : r.GetDouble(3), (int)r.GetInt64(4)));
        return points;
    }

    /// <summary>
    /// Uptime trend: per bucket, the percentage of ping results that received at least one reply
    /// (<c>loss_percent &lt; 100</c>). This mirrors <c>UptimeCalculator</c>'s definition of
    /// availability — the share of measurements that were up — applied to the ping table, where
    /// "up" means any reply came back. Bucketing is SQL-side for the same bounded-result reason
    /// as <see cref="GetLatencyTrendAsync"/>; if the requested bucket size would produce more
    /// than <see cref="MaxTrendPoints"/> buckets, the bucket width is widened to fit the cap.
    /// Buckets with no samples are omitted.
    /// </summary>
    public async Task<IReadOnlyList<UptimePoint>> GetUptimeTrendAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, double bucketHours)
    {
        var points = new List<UptimePoint>();
        if (toUtc <= fromUtc) return points;
        if (bucketHours <= 0) throw new ArgumentOutOfRangeException(nameof(bucketHours), "Bucket size must be positive.");
        var totalSeconds = (toUtc - fromUtc).TotalSeconds;
        var widthSeconds = Math.Max(1L, (long)Math.Ceiling(bucketHours * 3600));
        if (Math.Ceiling(totalSeconds / widthSeconds) > MaxTrendPoints)
            widthSeconds = (long)Math.Ceiling(totalSeconds / MaxTrendPoints);
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT MAX(0, CAST((CAST(strftime('%s', created_at) AS INTEGER) - $fromEpoch) / $width AS INTEGER)) AS bucket,
                   COUNT(*), SUM(CASE WHEN loss_percent < 100 THEN 1 ELSE 0 END)
            FROM ping_results
            WHERE created_at>=$from AND created_at<$to
            GROUP BY bucket ORDER BY bucket LIMIT $cap
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$fromEpoch", fromUtc.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$width", widthSeconds);
        cmd.Parameters.AddWithValue("$cap", MaxTrendPoints);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var count = (int)r.GetInt64(1);
            var up = (int)r.GetInt64(2);
            points.Add(new UptimePoint(fromUtc.AddSeconds(r.GetInt64(0) * widthSeconds),
                count == 0 ? 0 : Math.Round(up * 100.0 / count, 2), count, up));
        }
        return points;
    }

    // ── Legacy / exported-JSON import ────────────────────────────────────────

    /// <summary>
    /// Imports exported JSON session files into the sessions tables. <paramref name="path"/> may
    /// be a single file or a directory (every <c>*.json</c> file in it is tried; files that are
    /// not valid session exports are skipped in directory mode). The expected shape is exactly
    /// what <see cref="SessionRepository.ExportSessionAsync"/> writes: a JSON-serialized
    /// <see cref="SessionDetail"/> (Session, PingResults, DnsResults, MonitorSamples, Events, …);
    /// the actual row insertion is delegated to <see cref="SessionRepository.ImportSessionAsync"/>.
    /// Idempotent by file name: after a successful import an <c>app_settings</c> marker
    /// (<c>history-import:&lt;file name&gt;</c> → imported session id) is recorded, and a file
    /// whose marker still points at an existing session is not imported again.
    /// Returns the number of sessions newly imported.
    /// </summary>
    public async Task<int> ImportLegacyHistoryAsync(string path)
    {
        if (File.Exists(path))
            return await ImportOneFileAsync(path) ? 1 : 0;
        if (!Directory.Exists(path))
            throw new FileNotFoundException("Legacy history path is neither a file nor a directory.", path);
        var imported = 0;
        foreach (var file in Directory.GetFiles(path, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (await ImportOneFileAsync(file)) imported++;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                // Not a session export — skip it and keep importing the rest of the folder.
                // v2.3.0 (Task 3): the skip is recorded (file name + exception
                // type only) instead of vanishing; a folder of unrelated JSON
                // files was indistinguishable from lost history before this.
                _diagnostics?.Add("History",
                    $"Legacy history import skipped '{Path.GetFileName(file)}': not a valid session export ({ex.GetType().Name}).");
            }
        }
        return imported;
    }

    private async Task<bool> ImportOneFileAsync(string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        await using (var c = _db.OpenConnection())
        {
            await using var marker = c.CreateCommand();
            marker.CommandText = "SELECT value FROM app_settings WHERE key=$k";
            marker.Parameters.AddWithValue("$k", ImportMarkerPrefix + fileName);
            if (await marker.ExecuteScalarAsync() is string existing &&
                long.TryParse(existing, out var existingId))
            {
                await using var check = c.CreateCommand();
                check.CommandText = "SELECT COUNT(*) FROM sessions WHERE id=$id";
                check.Parameters.AddWithValue("$id", existingId);
                if (Convert.ToInt64(await check.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0) return false;
            }
        }

        // Validate the shape before importing so a non-export JSON file fails (single-file mode)
        // or is skipped (directory mode) instead of half-creating a session.
        var json = await File.ReadAllTextAsync(filePath);
        var detail = JsonSerializer.Deserialize<SessionDetail>(json)
            ?? throw new InvalidDataException("The file is not a valid session export.");
        if (detail.Session is null)
            throw new InvalidDataException("The file is not a valid session export (no Session).");

        var sessions = new SessionRepository(_db);
        var sessionId = await sessions.ImportSessionAsync(filePath);

        await using var c2 = _db.OpenConnection();
        await using var set = c2.CreateCommand();
        set.CommandText = "INSERT INTO app_settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v";
        set.Parameters.AddWithValue("$k", ImportMarkerPrefix + fileName);
        set.Parameters.AddWithValue("$v", sessionId.ToString(CultureInfo.InvariantCulture));
        await set.ExecuteNonQueryAsync();
        return true;
    }
}
