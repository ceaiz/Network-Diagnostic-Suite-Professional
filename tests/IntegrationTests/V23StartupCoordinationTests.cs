using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Infrastructure.Database;
using Xunit;

namespace NetworkDiagnostic.IntegrationTests;

/// <summary>
/// v2.3.0 (Task 1): off-thread database initialization. App.OnStartup now
/// dispatches initialization via <see cref="Database.StartInitialization"/>
/// and data-dependent startup work awaits <see cref="Database.ReadyTask"/>;
/// these tests pin the contract: idempotent single initialization, the
/// ready-task is the shared initialization task, and the full migration
/// chain has run by the time the ready-task completes.
/// </summary>
public sealed class V23StartupCoordinationTests
{
    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), "ndsp-v23-" + Guid.NewGuid().ToString("N"), "data.db");

    [Fact]
    public async Task StartInitialization_is_idempotent_and_shares_one_task()
    {
        var db = new Database(TempDbPath(), NullLogger<Database>.Instance);
        var first = db.StartInitialization();
        var second = db.StartInitialization();
        Assert.Same(first, second);
        Assert.Same(first, db.ReadyTask);
        await first;
        // InitializeAsync (the pre-2.3 entry point) joins the same task.
        Assert.Same(first, db.InitializeAsync());
    }

    [Fact]
    public async Task ReadyTask_completes_only_after_full_migration_chain()
    {
        var path = TempDbPath();
        var db = new Database(path, NullLogger<Database>.Instance);
        await db.ReadyTask;
        await using var connection = db.OpenConnection();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(Migrations.All.Max(m => m.Version), version);
        // WAL was applied during initialization (persistent file property).
        await using var journal = connection.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", Convert.ToString(await journal.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task StartInitialization_on_existing_database_is_a_noop_migration_wise()
    {
        var path = TempDbPath();
        await new Database(path, NullLogger<Database>.Instance).InitializeAsync();
        // A second instance over the same file (the realistic cold start):
        // ready completes and the schema version is unchanged.
        var cold = new Database(path, NullLogger<Database>.Instance);
        await cold.ReadyTask;
        await using var connection = cold.OpenConnection();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        Assert.Equal(Migrations.All.Max(m => m.Version),
            Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }
}
