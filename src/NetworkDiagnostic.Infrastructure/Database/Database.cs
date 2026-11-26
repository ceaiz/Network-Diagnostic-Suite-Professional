using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace NetworkDiagnostic.Infrastructure.Database;

public interface IDatabase
{
    string ConnectionString { get; }

    /// <summary>Path of the SQLite database file (v2.7.0: the System Status
    /// page reports its size/availability through this instead of
    /// re-deriving the app-data location).</summary>
    string DatabaseFilePath { get; }
    SqliteConnection OpenConnection();
    Task InitializeAsync();
    Task BackupAsync(string destinationPath);

    // ── v2.3.0 (Task 1): off-thread initialization ──────────────────────
    /// <summary>Starts initialization on a thread-pool thread (idempotent)
    /// and returns the shared initialization task immediately, without
    /// blocking the calling (UI) thread. Safe to call any number of times.</summary>
    Task StartInitialization();

    /// <summary>The shared initialization task: start it (via
    /// <see cref="StartInitialization"/>) if it has not started yet, then
    /// await completion. Data-dependent services await this before their
    /// first query so migrations always complete before any other access.</summary>
    Task ReadyTask { get; }
}

/// <summary>SQLite access with versioned migrations. Enables WAL journaling once at
/// initialization (persistent property of the database file) plus per-connection foreign keys
/// and a busy timeout.</summary>
public sealed class Database : IDatabase
{
    private readonly string _connectionString;
    private readonly ILogger<Database> _logger;
    private readonly object _initSync = new();
    private Task? _initTask;

    public Database(string databasePath, ILogger<Database> logger)
    {
        _logger = logger;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        DatabaseFilePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
    }

    public string ConnectionString => _connectionString;

    public string DatabaseFilePath { get; }

    public SqliteConnection OpenConnection()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var fk = c.CreateCommand();
        fk.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        fk.ExecuteNonQuery();
        return c;
    }

    // ── v2.3.0 (Task 1): initialization used to run entirely on the caller's
    // thread context: App.OnStartup awaited InitializeAsync() before creating
    // the main window, so connection open + WAL pragma + version check + the
    // full migration chain all delayed first paint. Initialization now runs
    // on a thread-pool thread; the UI thread only dispatches it and the main
    // window is shown while it completes. Callers that need the schema await
    // ReadyTask. Behaviour is unchanged: the same pragmas and the same
    // migration chain, in the same order, exactly once.
    public Task StartInitialization()
    {
        lock (_initSync)
        {
            // v2.5 audit fix: a faulted initialization used to be cached
            // forever — every later caller rethrew the same (possibly
            // transient) failure for the life of the process. A faulted
            // task is dropped so the next call retries initialization.
            if (_initTask is { IsFaulted: true }) _initTask = null;
            return _initTask ??= Task.Run(InitializeCoreAsync);
        }
    }

    public Task ReadyTask => StartInitialization();

    public Task InitializeAsync() => StartInitialization();

    private async Task InitializeCoreAsync()
    {
        await using var connection = OpenConnection();
        // WAL journaling is a persistent database property: set it once at initialization so
        // readers and writers stop blocking each other. busy_timeout is re-applied per connection.
        await using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            await wal.ExecuteNonQueryAsync().ConfigureAwait(false);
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
                    await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                await using var v = connection.CreateCommand();
                v.Transaction = tx;
                v.CommandText = $"PRAGMA user_version={migration.Version}";
                await v.ExecuteNonQueryAsync().ConfigureAwait(false);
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
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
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
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        _logger.LogInformation("Database backed up to {Path}", full);
    }
}
