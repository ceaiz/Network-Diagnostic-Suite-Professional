using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>Migration v3, speed-test persistence, SQL-side trend bucketing, AnalyticsEngine
/// trend delegation, and exported-JSON history import (temp-file SQLite, from-scratch migrations).</summary>
public sealed class TrendHistoryTests : IDisposable
{
    private static readonly DateTimeOffset Base = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-trends-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;
    private readonly MeasurementWriter _writer;
    private readonly HistoryTrendRepository _history;
    private readonly long _sessionId;

    public TrendHistoryTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        _writer = new MeasurementWriter(_db);
        _history = new HistoryTrendRepository(_db);
        _sessionId = _sessions.CreateSessionAsync("trend seed", "diagnostic", null).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private async Task InsertPingAsync(string target, DateTimeOffset createdAt, double? avgMs, double lossPercent)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ping_results(session_id,target,sent,received,loss_percent,min_ms,max_ms,avg_ms,created_at)
            VALUES($s,$t,4,$rec,$loss,$avg,$avg,$avg,$created)
            """;
        cmd.Parameters.AddWithValue("$s", _sessionId);
        cmd.Parameters.AddWithValue("$t", target);
        cmd.Parameters.AddWithValue("$rec", lossPercent < 100 ? 4 : 0);
        cmd.Parameters.AddWithValue("$loss", lossPercent);
        if (avgMs.HasValue) cmd.Parameters.AddWithValue("$avg", avgMs.Value); else cmd.Parameters.AddWithValue("$avg", DBNull.Value);
        cmd.Parameters.AddWithValue("$created", createdAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task MigrationV5_CreatesSpeedTestTopologyAndMultiTargetSamplesTables_AndInitializeIsIdempotent()
    {
        await _db.InitializeAsync(); // second run must be a no-op (migration idempotency)
        await _db.InitializeAsync();
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        // v5 added multi_target_samples (v2.8.0, item 6 follow-through);
        // v4 added topology_snapshots (v2.2.0); v3 added speedtest_results.
        Assert.Equal(5, Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='speedtest_results'";
        Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='topology_snapshots'";
        Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='multi_target_samples'";
        Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='index' AND name='idx_ping_created'";
        Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task SpeedTest_RoundTrip_NewestFirst_WithRangeFilter()
    {
        var idMiddle = await _history.RecordSpeedTestAsync(Base.AddHours(1), 100.5, 40.25, 12.5, "https://speed.example", null);
        await _history.RecordSpeedTestAsync(Base.AddHours(3), 90, 35, 15, "https://speed.example", null);
        await _history.RecordSpeedTestAsync(Base.AddHours(2), null, null, null, null, "timeout");
        await _history.RecordSpeedTestAsync(Base.AddHours(9), 1, 1, 1, null, null); // outside window

        var results = await _history.GetSpeedTestsAsync(Base, Base.AddHours(4));
        Assert.Equal(3, results.Count);
        Assert.Equal(Base.AddHours(3), results[0].TimestampUtc); // newest first
        Assert.Equal(Base.AddHours(2), results[1].TimestampUtc);
        Assert.Equal("timeout", results[1].Error);
        Assert.Null(results[1].DownloadMbps);
        Assert.Equal(idMiddle, results[2].Id);
        Assert.Equal(100.5, results[2].DownloadMbps);
        Assert.Equal(40.25, results[2].UploadMbps);
        Assert.Equal(12.5, results[2].LatencyMs);
        Assert.Equal("https://speed.example", results[2].ServerUrl);
    }

    [Fact]
    public async Task LatencyTrend_BucketsAveragesMinMaxCounts_AndFiltersTarget()
    {
        await InsertPingAsync("a", Base.AddMinutes(5), 10, 0);
        await InsertPingAsync("a", Base.AddMinutes(50), 20, 0);
        await InsertPingAsync("a", Base.AddHours(1).AddMinutes(10), 30, 0);
        // hour 2 intentionally empty — bucket omitted
        await InsertPingAsync("a", Base.AddHours(3).AddMinutes(1), 50, 0);
        await InsertPingAsync("a", Base.AddHours(3).AddMinutes(2), 60, 0);
        await InsertPingAsync("a", Base.AddHours(3).AddMinutes(3), 70, 0);
        await InsertPingAsync("other", Base.AddMinutes(5), 999, 0);

        var trend = await _history.GetLatencyTrendAsync("a", Base, Base.AddHours(4), maxPoints: 4);
        Assert.Equal(3, trend.Count);
        Assert.Equal(Base, trend[0].BucketStartUtc);
        Assert.Equal(15, trend[0].AvgMs);
        Assert.Equal(10, trend[0].MinMs);
        Assert.Equal(20, trend[0].MaxMs);
        Assert.Equal(2, trend[0].SampleCount);
        Assert.Equal(Base.AddHours(1), trend[1].BucketStartUtc);
        Assert.Equal(30, trend[1].AvgMs);
        Assert.Equal(Base.AddHours(3), trend[2].BucketStartUtc);
        Assert.Equal(60, trend[2].AvgMs);
        Assert.Equal(3, trend[2].SampleCount);
    }

    [Fact]
    public async Task LatencyTrend_NeverExceedsMaxPoints_AndCountsAllSamples()
    {
        for (var i = 0; i < 100; i++)
            await InsertPingAsync("a", Base.AddHours(i).AddMinutes(1), i, 0);

        var trend = await _history.GetLatencyTrendAsync("a", Base, Base.AddHours(100), maxPoints: 10);
        Assert.True(trend.Count <= 10, $"Expected at most 10 buckets, got {trend.Count}.");
        Assert.Equal(100, trend.Sum(p => p.SampleCount));
    }

    [Fact]
    public async Task UptimeTrend_PerBucketPercent_UpMeansAnyReply()
    {
        await InsertPingAsync("a", Base.AddMinutes(1), 10, 0);
        await InsertPingAsync("a", Base.AddMinutes(2), 10, 0);
        await InsertPingAsync("a", Base.AddMinutes(3), 10, 50);
        await InsertPingAsync("a", Base.AddMinutes(4), null, 100); // total loss = down
        await InsertPingAsync("a", Base.AddHours(1).AddMinutes(1), null, 100);
        await InsertPingAsync("a", Base.AddHours(1).AddMinutes(2), null, 100);

        var trend = await _history.GetUptimeTrendAsync(Base, Base.AddHours(2), bucketHours: 1);
        Assert.Equal(2, trend.Count);
        Assert.Equal(75, trend[0].UptimePercent);
        Assert.Equal(4, trend[0].SampleCount);
        Assert.Equal(3, trend[0].UpSamples);
        Assert.Equal(0, trend[1].UptimePercent);
        Assert.Equal(2, trend[1].SampleCount);
    }

    [Fact]
    public async Task ImportLegacyHistory_ImportsExportedSession_IdempotentByFileName()
    {
        // Build a real exported-JSON session file using the app's own exporter.
        var sourceId = await _sessions.CreateSessionAsync("legacy source", "diagnostic", "notes");
        await _writer.SavePingAsync(sourceId, new PingResult("1.1.1.1",
            [new PingPacket(1, true, 10, "1.1.1.1", "Success", Base)],
            new PingStatistics("1.1.1.1", 1, 1, 0, 10, 10, 10, 10, null, null, EndpointFamily.IPv4), Base));
        await _sessions.CompleteSessionAsync(sourceId, 66, null);
        var exportPath = Path.Combine(_root, "legacy_export.json");
        await _sessions.ExportSessionAsync(sourceId, exportPath);

        // Import into a fresh database.
        var freshDb = new Database(Path.Combine(_root, "fresh", "data.db"), NullLogger<Database>.Instance);
        await freshDb.InitializeAsync();
        var freshSessions = new SessionRepository(freshDb);
        var freshHistory = new HistoryTrendRepository(freshDb);

        Assert.Equal(1, await freshHistory.ImportLegacyHistoryAsync(exportPath));
        var imported = await freshSessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 10));
        var only = Assert.Single(imported);
        var detail = await freshSessions.GetSessionDetailAsync(only.Id);
        Assert.NotNull(detail);
        Assert.Single(detail!.PingResults);
        Assert.Equal(66, detail.Session.QualityScore);

        // Second import of the same file name is a no-op.
        Assert.Equal(0, await freshHistory.ImportLegacyHistoryAsync(exportPath));
        Assert.Single(await freshSessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 10)));

        // Directory mode: a renamed copy imports; a non-export JSON file is skipped.
        var dir = Path.Combine(_root, "legacy-dir");
        Directory.CreateDirectory(dir);
        File.Copy(exportPath, Path.Combine(dir, "renamed_export.json"));
        await File.WriteAllTextAsync(Path.Combine(dir, "junk.json"), "{ not a session export");
        Assert.Equal(1, await freshHistory.ImportLegacyHistoryAsync(dir));
        Assert.Equal(2, (await freshSessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 10))).Count);
    }

    [Fact]
    public async Task AnalyticsEngine_TrendMethods_DelegateToInjectedSource()
    {
        await InsertPingAsync("a", Base.AddMinutes(5), 20, 0);
        await InsertPingAsync("a", Base.AddMinutes(35), 40, 100);

        var engine = new AnalyticsEngine(new RepoTrendSource(_history));
        // maxPoints: 1 forces a single bucket spanning the whole hour.
        var latency = await engine.LatencyTrend("a", Base, Base.AddHours(1), maxPoints: 1);
        var point = Assert.Single(latency);
        Assert.Equal(30, point.AvgMs);
        Assert.Equal(2, point.SampleCount);
        var uptime = await engine.UptimeTrend(Base, Base.AddHours(1), bucketHours: 1);
        Assert.Equal(50, Assert.Single(uptime).UptimePercent);

        // No source injected: existing constructor path still works, trends are empty.
        var bare = new AnalyticsEngine();
        Assert.Empty(await bare.LatencyTrend("a", Base, Base.AddHours(1)));
        Assert.Empty(await bare.UptimeTrend(Base, Base.AddHours(1)));
    }

    /// <summary>Composition-root style adapter: Analytics cannot reference Infrastructure,
    /// so the repository is adapted to the engine's <see cref="IHistoryTrendSource"/> here.</summary>
    private sealed class RepoTrendSource(HistoryTrendRepository repo) : IHistoryTrendSource
    {
        public async Task<IReadOnlyList<LatencyTrendPoint>> GetLatencyTrendAsync(
            string target, DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints)
            => (await repo.GetLatencyTrendAsync(target, fromUtc, toUtc, maxPoints))
                .Select(p => new LatencyTrendPoint(p.BucketStartUtc, p.AvgMs, p.MinMs, p.MaxMs, p.SampleCount)).ToList();

        public async Task<IReadOnlyList<UptimeTrendPoint>> GetUptimeTrendAsync(
            DateTimeOffset fromUtc, DateTimeOffset toUtc, double bucketHours)
            => (await repo.GetUptimeTrendAsync(fromUtc, toUtc, bucketHours))
                .Select(p => new UptimeTrendPoint(p.BucketStartUtc, p.UptimePercent, p.SampleCount, p.UpSamples)).ToList();
    }
}
