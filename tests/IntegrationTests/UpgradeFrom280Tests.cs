using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.9.0 upgrade gate: a 2.8.0 installation must move to 2.9.0 without
/// losing anything. 2.9 adds NO database migration (schema stays v5),
/// so the gate proves: (1) a 2.8.0 settings.json loads with every user
/// value preserved and the new 2.9 keys at their defaults; (2) a v5
/// database opens unchanged, its sessions and multi-target samples
/// intact and readable through the 2.9 repositories.
/// </summary>
public sealed class UpgradeFrom280Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-upgrade280-" + Guid.NewGuid().ToString("N"));

    public UpgradeFrom280Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Upgrade_Settings280Json_Loads_PreservesValues_NewKeysDefault()
    {
        // A 2.8.0 settings.json: user values set, none of the 2.9 keys
        // (watchdog window, Monitoring layout state, summary stamp).
        const string json280 = """
        {
          "Theme": "Dark",
          "PingCount": 5,
          "MonitorIntervalSeconds": 7,
          "DashboardPort": 8443,
          "GuiLanguage": "fa",
          "MultiTargetEnabled": true,
          "MonitorTargets": [
            { "Name": "Gateway", "Host": "192.168.1.1", "Group": "LAN", "Kind": "Ping" }
          ],
          "HistoryRetentionDays": 45
        }
        """;

        var loaded = JsonSerializer.Deserialize<AppSettings>(json280, AppSettings.JsonOptions);

        Assert.NotNull(loaded);
        Assert.Equal("Dark", loaded.Theme);
        Assert.Equal(5, loaded.PingCount);
        Assert.Equal(7, loaded.MonitorIntervalSeconds);
        Assert.Equal(8443, loaded.DashboardPort);
        Assert.Equal("fa", loaded.GuiLanguage);
        Assert.True(loaded.MultiTargetEnabled);
        Assert.Equal(45, loaded.HistoryRetentionDays);
        var target = Assert.Single(loaded.MonitorTargets);
        Assert.Equal("Gateway", target.Name);

        // The 2.9 additions arrive at their documented defaults.
        // (The stall window's default rose 3 → 15 in 2.9.2, Bug 1: the
        // 3 s window misread a silent adapter as a pipeline stall.)
        Assert.Equal(15, loaded.PipelineStallWindowSeconds);
        Assert.Equal("Comfortable", loaded.MonitoringChartPreset);
        Assert.Equal("Name", loaded.MonitoringOverlaySort);
        Assert.True(loaded.MonitoringEventsNewestFirst);
        Assert.Null(loaded.MonitoringTargetsSort);
        Assert.Null(loaded.MonitoringAnomaliesSort);
        Assert.Null(loaded.LastSmartSummaryUtc);
    }

    [Fact]
    public async Task Upgrade_DatabaseV5_OpensUnchanged_DataIntactAndReadable()
    {
        var dbPath = Path.Combine(_root, "data.db");

        // Build the v5 database exactly as 2.8.0 shipped it.
        await using (var connection = new SqliteConnection($"Data Source={dbPath}"))
        {
            await connection.OpenAsync();
            foreach (var migration in Migrations.All.Where(m => m.Version <= 5))
            {
                await using var tx = connection.BeginTransaction();
                foreach (var batch in migration.Statements.Split(";\n---\n", StringSplitOptions.RemoveEmptyEntries))
                {
                    await using var cmd = connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = batch.Trim();
                    await cmd.ExecuteNonQueryAsync();
                }
                await using var v = connection.CreateCommand();
                v.Transaction = tx;
                v.CommandText = $"PRAGMA user_version={migration.Version}";
                await v.ExecuteNonQueryAsync();
                await tx.CommitAsync();
            }
            await using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO sessions(id, name, type, started_at) VALUES (1, 'owner-280-session', 'monitor', '2026-11-26T09:00:00Z');
                INSERT INTO multi_target_samples(target_name, host, timestamp, latency_ms, reachable)
                    VALUES ('Gateway', '192.168.1.1', '2026-11-26T09:01:00.0000000+00:00', 12.5, 1);
                INSERT INTO multi_target_samples(target_name, host, timestamp, latency_ms, reachable)
                    VALUES ('Gateway', '192.168.1.1', '2026-11-26T09:02:00.0000000+00:00', NULL, 0);
                """;
            await seed.ExecuteNonQueryAsync();
        }

        // Opening with the 2.9 Database must not migrate or lose anything.
        var db = new Database(dbPath, NullLogger<Database>.Instance);
        await db.InitializeAsync();

        using var read = db.OpenConnection();
        using var versionCmd = read.CreateCommand();
        versionCmd.CommandText = "PRAGMA user_version";
        Assert.Equal(5L, (long)(await versionCmd.ExecuteScalarAsync())!);

        using var sessionCmd = read.CreateCommand();
        sessionCmd.CommandText = "SELECT name FROM sessions WHERE id=1";
        Assert.Equal("owner-280-session", (string?)(await sessionCmd.ExecuteScalarAsync()));

        // The seeded samples read back through the 2.9 repository.
        var samples = new MultiTargetSampleRepository(db);
        var series = await samples.QueryAsync(null);
        var gateway = Assert.Single(series);
        Assert.Equal("Gateway", gateway.Name);
        Assert.Equal(2, gateway.Points.Count);
        Assert.Equal(12.5, gateway.Points[0].LatencyMs);
        Assert.True(gateway.Points[0].Reachable);
        Assert.Null(gateway.Points[1].LatencyMs);
        Assert.False(gateway.Points[1].Reachable);
    }
}
