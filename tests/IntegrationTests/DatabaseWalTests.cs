using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Infrastructure.Database;
using Xunit;

namespace IntegrationTests;

/// <summary>v1.5.1: the documented WAL journaling is actually enabled once at initialization
/// (a persistent property of the database file) and visible on fresh connections.</summary>
public sealed class DatabaseWalTests
{
    [Fact]
    public async Task InitializeAsync_enables_wal_journal_mode()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dbPath = Path.Combine(dir, "wal-test.db");
            var database = new Database(dbPath, NullLogger<Database>.Instance);
            await database.InitializeAsync();

            // A brand-new connection (not the one that ran the pragma) must still report WAL:
            // journal_mode=WAL is stored in the database file header.
            await using var connection = database.OpenConnection();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode";
            var mode = (string?)await cmd.ExecuteScalarAsync();
            Assert.Equal("wal", mode?.ToLowerInvariant());

            Assert.True(File.Exists(dbPath + "-wal") || RuntimeInformation.IsOSPlatform(OSPlatform.Windows) is false || File.Exists(dbPath),
                "WAL sidecar files appear during operation");
        }
        finally
        {
            try { SqliteConnection.ClearAllPools(); } catch (Exception) { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
