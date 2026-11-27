using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>
/// v2.9.0 (Part C): regression tests for the SessionRepository audit
/// findings — search-after-LIMIT (#19), traceroute run merging with
/// fabricated timestamps (#18), and the silently lossy session import
/// (#8). Real SQLite file, real repositories.
/// </summary>
public sealed class SessionRepositoryAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-session-audit-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;
    private readonly MeasurementWriter _writer;

    public SessionRepositoryAuditTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        _writer = new MeasurementWriter(_db);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task ListSessions_Search_FindsMatchesBeyondTheLimitWindow()
    {
        // Finding 19: the search filter ran in memory AFTER the SQL
        // LIMIT, so an older matching session was invisible.
        var needle = await _sessions.CreateSessionAsync("needle-session", "monitor", null);
        for (var i = 0; i < 5; i++)
            await _sessions.CreateSessionAsync($"filler-{i}", "monitor", null);

        var found = await _sessions.ListSessionsAsync(
            new SessionFilter("needle", null, null, null, Limit: 3));
        Assert.Contains(found, s => s.Id == needle);
    }

    [Fact]
    public async Task SessionDetail_TwoTraceRunsToTheSameTarget_StaySeparateWithRealTimestamps()
    {
        // Finding 18: runs to one target merged into a single result
        // whose CreatedAt was fabricated as "now".
        var id = await _sessions.CreateSessionAsync("traces", "diagnostic", null);
        var t1 = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 11, 20, 11, 0, 0, TimeSpan.Zero);
        await _writer.SaveTraceAsync(id, new TracerouteResult("example.com", "IPv4",
            [new TracerouteHopResult(1, "192.168.1.1", null, 1.5, false, "IPv4")], t1));
        await _writer.SaveTraceAsync(id, new TracerouteResult("example.com", "IPv4",
            [new TracerouteHopResult(1, "192.168.1.1", null, 2.5, false, "IPv4"),
             new TracerouteHopResult(2, "10.0.0.1", null, 9.0, false, "IPv4")], t2));

        var detail = await _sessions.GetSessionDetailAsync(id);
        Assert.NotNull(detail);
        Assert.Equal(2, detail.Traceroutes.Count);
        Assert.Contains(detail.Traceroutes, t => t.CreatedAt == t1 && t.Hops.Count == 1);
        Assert.Contains(detail.Traceroutes, t => t.CreatedAt == t2 && t.Hops.Count == 2);
    }

    [Fact]
    public async Task Import_RoundTripsTracesHttpAndTheOriginalEndTime()
    {
        // Finding 8: import used to keep only pings/DNS/samples/events
        // and stamp EndedAt = now.
        var id = await _sessions.CreateSessionAsync("roundtrip", "diagnostic", "notes");
        var traceAt = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        await _writer.SaveTraceAsync(id, new TracerouteResult("example.com", "IPv4",
            [new TracerouteHopResult(1, "192.168.1.1", null, 1.5, false, "IPv4")], traceAt));
        await _writer.SaveHttpAsync(id, new HttpProbeResultModel("https://example.com", true, 12, 20, 30, 40, 102, 200,
            "OK", 1234, "TLS1.3", "CN=example.com", "CN=CA", traceAt.AddDays(30),
            new Dictionary<string, string>(), null, traceAt));
        var endedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        await _sessions.CompleteSessionAsync(id, 88, "notes", endedAt);

        var file = Path.Combine(_root, "export.json");
        await _sessions.ExportSessionAsync(id, file);
        var importedId = await _sessions.ImportSessionAsync(file);

        var detail = await _sessions.GetSessionDetailAsync(importedId);
        Assert.NotNull(detail);
        Assert.Single(detail.Traceroutes);
        Assert.Single(detail.HttpResults);
        Assert.Equal(endedAt, detail.Session.EndedAt);
        Assert.Equal(88, detail.Session.QualityScore);
    }
}
