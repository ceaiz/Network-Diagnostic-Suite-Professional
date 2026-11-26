using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>
/// v2.7.0 (§2.8): bounded-batch history retention against real SQLite
/// files — the session purge (SessionRepository.PurgeOlderThanAsync) and
/// the new network-event purge (EventRepository.DeleteOlderThanAsync)
/// must delete ONLY rows strictly older than the cutoff, return the exact
/// total, and stay correct across batch boundaries (batch = 500 rows).
/// </summary>
public sealed class RetentionPurgeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-retention-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;
    private readonly EventRepository _events;

    public RetentionPurgeTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        _events = new EventRepository(_db);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private async Task SetAllSessionsStartedAt(DateTimeOffset when)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE sessions SET started_at=$t";
        cmd.Parameters.AddWithValue("$t", when.ToString("O"));
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task InsertEventsAsync(long sessionId, int count, DateTimeOffset timestamp)
    {
        await using var c = _db.OpenConnection();
        await using var tx = c.BeginTransaction();
        for (var i = 0; i < count; i++)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO network_events(session_id,timestamp,category,severity,target,message,evidence) " +
                "VALUES($s,$ts,'Latency','Warning','host','msg','ev')";
            cmd.Parameters.AddWithValue("$s", sessionId);
            cmd.Parameters.AddWithValue("$ts", timestamp.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        tx.Commit();
    }

    private async Task<int> CountRowsAsync(string table)
    {
        await using var c = _db.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT count(*) FROM {table}";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task SessionPurge_AcrossBatchBoundary_DeletesOnlyOlder_ReturnsTotal()
    {
        var oldCount = SessionRepository.PurgeBatchSize * 2 + 25; // 1025: two full batches + a partial
        for (var i = 0; i < oldCount; i++)
            await _sessions.CreateSessionAsync("old", "diagnostic", null);
        await SetAllSessionsStartedAt(DateTimeOffset.UtcNow.AddDays(-90));
        for (var i = 0; i < 3; i++)
            await _sessions.CreateSessionAsync("new", "diagnostic", null);

        var removed = await _sessions.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));

        Assert.Equal(oldCount, removed);
        Assert.Equal(3, await CountRowsAsync("sessions"));
    }

    [Fact]
    public async Task SessionPurge_SessionExactlyAtCutoff_IsKept()
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-30);
        await _sessions.CreateSessionAsync("edge", "diagnostic", null);
        await SetAllSessionsStartedAt(cutoff); // started_at == cutoff, purge is strictly-older

        var removed = await _sessions.PurgeOlderThanAsync(cutoff);

        Assert.Equal(0, removed);
        Assert.Equal(1, await CountRowsAsync("sessions"));
    }

    [Fact]
    public async Task EventPurge_AcrossBatchBoundary_DeletesOnlyOlder_ReturnsTotal()
    {
        var sessionId = await _sessions.CreateSessionAsync("host", "diagnostic", null);
        var oldCount = EventRepository.DeleteBatchSize * 2 + 10; // 1010
        await InsertEventsAsync(sessionId, oldCount, DateTimeOffset.UtcNow.AddDays(-90));
        await InsertEventsAsync(sessionId, 2, DateTimeOffset.UtcNow);

        var removed = await _events.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));

        Assert.Equal(oldCount, removed);
        Assert.Equal(2, await CountRowsAsync("network_events"));
        var remaining = await _events.QueryAsync(null, null, null, null, null, 10);
        Assert.Equal(2, remaining.Count);
    }

    [Fact]
    public async Task EventPurge_NothingOld_RemovesZero()
    {
        var sessionId = await _sessions.CreateSessionAsync("host", "diagnostic", null);
        await _events.RecordAsync(new NetworkEvent(DateTimeOffset.UtcNow,
            EventCategory.Latency, EventSeverity.Warning, "1.1.1.1", "fresh", "ev", sessionId));

        var removed = await _events.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));

        Assert.Equal(0, removed);
        Assert.Equal(1, await CountRowsAsync("network_events"));
    }
}
