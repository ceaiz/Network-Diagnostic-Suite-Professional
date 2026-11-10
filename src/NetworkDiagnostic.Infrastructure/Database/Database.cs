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

/// <summary>SQLite access with versioned migrations. Enables WAL journaling once at
/// initialization (persistent property of the database file) plus per-connection foreign keys
/// and a busy timeout.</summary>
public sealed class Database : IDatabase
{
    private readonly string _connectionString;
    private readonly ILogger<Database> _logger;

    public Database(string databasePath, ILogger<Database> logger)
    {
        _logger = logger;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
    }

    public string ConnectionString => _connectionString;

    public SqliteConnection OpenConnection()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var fk = c.CreateCommand();
        fk.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        fk.ExecuteNonQuery();
        return c;
    }

    public async Task InitializeAsync()
    {
        await using var connection = OpenConnection();
        // WAL journaling is a persistent database property: set it once at initialization so
        // readers and writers stop blocking each other. busy_timeout is re-applied per connection.
        await using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            await wal.ExecuteNonQueryAsync();
        }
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
