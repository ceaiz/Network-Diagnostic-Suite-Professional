using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Infrastructure.Database;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>
/// v2.8.0 RELEASE GATE — upgrade from the owner's installed 2.7.0 state:
/// (a) a 2.7.0-format settings.json (profiles, multi-target list, the
/// webhook keys removed in 2.8.0, and the legacy DashboardWidgetOrder /
/// TopologyRediscoverySeconds keys) loads under 2.8.0 without error and
/// preserves every surviving user value; (b) a database at schema v4
/// (the 2.7.0 schema) migrates to v5 with its sessions/events intact and
/// the new multi_target_samples table created.
/// </summary>
public sealed class UpgradeFrom270Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-upgrade-" + Guid.NewGuid().ToString("N"));

    public UpgradeFrom270Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Upgrade_Settings270Json_LoadsAndPreservesUserValues_DropsRemovedKeys()
    {
        // A 2.7.0 settings.json: non-default user values throughout, one
        // monitoring profile, one settings profile, one multi-target entry,
        // webhook keys inside Notifications (channel removed in 2.8.0) and
        // two legacy top-level keys no current code defines.
        const string json270 = """
        {
          "Theme": "Light",
          "PingCount": 7,
          "PingTimeoutMs": 2222,
          "MonitorIntervalSeconds": 9,
          "DashboardPort": 9999,
          "DashboardUseHttps": true,
          "GuiLanguage": "fa",
          "ActiveMonitoringProfile": "Home",
          "MonitoringProfiles": [
            { "Name": "Home", "InternetHost": "9.9.9.9", "DnsName": "example.org",
              "HttpUrl": "https://example.org", "IntervalSeconds": 12 }
          ],
          "SettingsProfiles": [
            { "Name": "Travel", "Settings": { "PingCount": 3, "Theme": "Dark" } }
          ],
          "ActiveSettingsProfileName": "Travel",
          "MultiTargetEnabled": true,
          "MonitorTargets": [
            { "Name": "Router", "Host": "192.168.1.1", "Group": "LAN", "Kind": "Ping" }
          ],
          "Notifications": {
            "Enabled": true,
            "SoundOnAlert": true,
            "WebhookEnabled": true,
            "WebhookUrl": "https://hooks.example.com/removed",
            "WebhookFormat": "Generic"
          },
          "DashboardWidgetOrder": ["Status", "Charts", "Events"],
          "TopologyRediscoverySeconds": 300
        }
        """;

        var loaded = JsonSerializer.Deserialize<AppSettings>(json270, AppSettings.JsonOptions);

        Assert.NotNull(loaded);
        // Surviving user values are preserved exactly.
        Assert.Equal("Light", loaded.Theme);
        Assert.Equal(7, loaded.PingCount);
        Assert.Equal(2222, loaded.PingTimeoutMs);
        Assert.Equal(9, loaded.MonitorIntervalSeconds);
        Assert.Equal(9999, loaded.DashboardPort);
        Assert.True(loaded.DashboardUseHttps);
        Assert.Equal("fa", loaded.GuiLanguage);
        Assert.Equal("Home", loaded.ActiveMonitoringProfile);
        var profile = Assert.Single(loaded.MonitoringProfiles);
        Assert.Equal("9.9.9.9", profile.InternetHost);
        Assert.Equal(12, profile.IntervalSeconds);
        var settingsProfile = Assert.Single(loaded.SettingsProfiles);
        Assert.Equal("Travel", settingsProfile.Name);
        Assert.Equal(3, settingsProfile.Settings.PingCount);
        Assert.Equal("Travel", loaded.ActiveSettingsProfileName);
        Assert.True(loaded.MultiTargetEnabled);
        var target = Assert.Single(loaded.MonitorTargets);
        Assert.Equal("Router", target.Name);
        Assert.Equal("192.168.1.1", target.Host);
        Assert.True(loaded.Notifications.Enabled);
        Assert.True(loaded.Notifications.SoundOnAlert);

        // Removed/legacy keys are gone after the next save — nothing can
        // point at the removed webhook channel or the legacy settings.
        var reserialized = JsonSerializer.Serialize(loaded, AppSettings.JsonOptions);
        Assert.DoesNotContain("Webhook", reserialized);
        Assert.DoesNotContain("hooks.example.com", reserialized);
        Assert.DoesNotContain("DashboardWidgetOrder", reserialized);
        Assert.DoesNotContain("TopologyRediscoverySeconds", reserialized);
    }

    [Fact]
    public async Task Upgrade_DatabaseV4_MigratesToV5_WithDataIntact()
    {
        var dbPath = Path.Combine(_root, "data.db");

        // Build a v4 database with the v4 migration set, exactly the way the
        // migration runner applies them (same batches, same user_version
        // bookkeeping), then seed it with 2.7.0-era data.
        await using (var connection = new SqliteConnection($"Data Source={dbPath}"))
        {
            await connection.OpenAsync();
            foreach (var migration in Migrations.All.Where(m => m.Version <= 4))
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
                INSERT INTO sessions(id, name, type, started_at) VALUES (1, 'owner-270-session', 'monitor', '2026-11-24T10:00:00Z');
                INSERT INTO network_events(session_id, timestamp, category, severity, target, message)
                    VALUES (1, '2026-11-24T10:01:00Z', 'Connectivity', 'Warning', 'google.com', 'seeded 2.7.0 event');
                INSERT INTO network_events(session_id, timestamp, category, severity, target, message)
                    VALUES (NULL, '2026-11-24T10:02:00Z', 'Connectivity', 'Critical', 'down.example', 'sessionless event');
                """;
            await seed.ExecuteNonQueryAsync();
        }

        // Opening it with the 2.8.0 Database runs the real migration chain.
        var db = new Database(dbPath, NullLogger<Database>.Instance);
        await db.InitializeAsync();

        using var read = db.OpenConnection();
        using var versionCmd = read.CreateCommand();
        versionCmd.CommandText = "PRAGMA user_version";
        Assert.Equal(5L, (long)(await versionCmd.ExecuteScalarAsync())!);

        using var tableCmd = read.CreateCommand();
        tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='multi_target_samples'";
        Assert.Equal("multi_target_samples", (string?)(await tableCmd.ExecuteScalarAsync()));

        using var sessionCmd = read.CreateCommand();
        sessionCmd.CommandText = "SELECT name FROM sessions WHERE id=1";
        Assert.Equal("owner-270-session", (string?)(await sessionCmd.ExecuteScalarAsync()));

        using var eventCmd = read.CreateCommand();
        eventCmd.CommandText = "SELECT COUNT(*) FROM network_events";
        Assert.Equal(2L, (long)(await eventCmd.ExecuteScalarAsync())!);
    }
}
