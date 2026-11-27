using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.9.1 upgrade gate: a 2.9.0 installation must move to the 2.9.1
/// hotfix without losing anything. 2.9.1 adds NO settings keys and NO
/// database migration (schema stays v5), so the gate proves: (1) a
/// 2.9.0 settings.json — including the 2.9 keys with non-default user
/// values — loads with every value preserved; (2) a v5 database opens
/// unchanged, its sessions and multi-target samples intact and
/// readable through the 2.9.1 repositories.
/// </summary>
public sealed class UpgradeFrom290Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-upgrade290-" + Guid.NewGuid().ToString("N"));

    public UpgradeFrom290Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Upgrade_Settings290Json_Loads_PreservesEveryValue()
    {
        // A 2.9.0 settings.json with the 2.9 keys set to NON-default
        // user values — the hotfix must not reset any of them.
        const string json290 = """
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
          "HistoryRetentionDays": 45,
          "PipelineStallWindowSeconds": 9,
          "MonitoringChartPreset": "Large",
          "MonitoringOverlaySort": "Latency",
          "MonitoringEventsNewestFirst": false,
          "LastSmartSummaryUtc": "2026-11-27T05:30:00Z"
        }
        """;

        var loaded = JsonSerializer.Deserialize<AppSettings>(json290, AppSettings.JsonOptions);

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
        // The 2.9 keys survive the hotfix at the user's own values:
        Assert.Equal(9, loaded.PipelineStallWindowSeconds);
        Assert.Equal("Large", loaded.MonitoringChartPreset);
        Assert.Equal("Latency", loaded.MonitoringOverlaySort);
        Assert.False(loaded.MonitoringEventsNewestFirst);
        Assert.NotNull(loaded.LastSmartSummaryUtc);
    }

    [Fact]
    public async Task Upgrade_DatabaseV5_OpensUnchanged_DataIntactAndReadable()
    {
        var dbPath = Path.Combine(_root, "data.db");

        // Build the v5 database exactly as 2.9.0 shipped it.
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
                INSERT INTO sessions(id, name, type, started_at) VALUES (1, 'owner-290-session', 'monitor', '2026-11-27T09:00:00Z');
                INSERT INTO multi_target_samples(target_name, host, timestamp, latency_ms, reachable)
                    VALUES ('Gateway', '192.168.1.1', '2026-11-27T09:01:00.0000000+00:00', 12.5, 1);
                INSERT INTO multi_target_samples(target_name, host, timestamp, latency_ms, reachable)
                    VALUES ('Gateway', '192.168.1.1', '2026-11-27T09:02:00.0000000+00:00', NULL, 0);
                """;
            await seed.ExecuteNonQueryAsync();
        }

        // Opening with the 2.9.1 Database must not migrate or lose anything.
        var db = new Database(dbPath, NullLogger<Database>.Instance);
        await db.InitializeAsync();

        using var read = db.OpenConnection();
        using var versionCmd = read.CreateCommand();
        versionCmd.CommandText = "PRAGMA user_version";
        Assert.Equal(5L, (long)(await versionCmd.ExecuteScalarAsync())!);

        using var sessionCmd = read.CreateCommand();
        sessionCmd.CommandText = "SELECT name FROM sessions WHERE id=1";
        Assert.Equal("owner-290-session", (string?)(await sessionCmd.ExecuteScalarAsync()));

        // The seeded samples read back through the 2.9.1 repository.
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
