using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace NetworkDiagnostic.Infrastructure.Database;

public interface IDatabase
{
    string ConnectionString { get; }
    SqliteConnection OpenConnection();
    Task InitializeAsync();
    Task BackupAsync(string destinationPath);
}

/// <summary>SQLite access with versioned migrations. Uses WAL journaling and foreign keys.</summary>
public sealed class Database : IDatabase
{
    private readonly string _connectionString;
    private readonly ILogger<Database> _logger;

    public Database(string databasePath, ILogger<Database> logger)
    {
        _logger = logger;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Pooling keeps warm connections so per-operation Open/Close no longer pays
        // file-open cost, and WAL lets the monitoring writer proceed while the UI reads.
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true }.ToString();
    }

    public string ConnectionString => _connectionString;

    public SqliteConnection OpenConnection()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var fk = c.CreateCommand();
        // busy_timeout raised to 10s: page refreshes and monitor writes overlap, and
        // WAL makes readers/writers concurrent, so short lock waits resolve themselves.
        fk.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=10000; PRAGMA synchronous=NORMAL; PRAGMA journal_mode=WAL;";
        fk.ExecuteNonQuery();
        return c;
    }

    public async Task InitializeAsync()
    {
        await using var connection = OpenConnection();
        var version = GetVersion(connection);
        foreach (var migration in Migrations.All)
        {
            if (migration.Version <= version) continue;
            _logger.LogInformation("Applying database migration v{Version}", migration.Version);
            await using var tx = connection.BeginTransaction();
            try
            {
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
                tx.Commit();
            }
            catch (Exception ex)
            {
                tx.Rollback();
                _logger.LogError(ex, "Migration v{Version} failed", migration.Version);
                throw;
            }
        }
    }

    private static int GetVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public async Task BackupAsync(string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(full)) File.Delete(full);
        await using var source = OpenConnection();
        await using var cmd = source.CreateCommand();
        cmd.CommandText = "VACUUM INTO $path";
        cmd.Parameters.AddWithValue("$path", full);
        await cmd.ExecuteNonQueryAsync();
        _logger.LogInformation("Database backed up to {Path}", full);
    }
}
