using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using Xunit;

namespace IntegrationTests;

/// <summary>
/// v2.3.0 (Tasks 2a + 2b), against a real SQLite database. Reproduces the
/// session_19.json defect — a monitor session (gateway target youtube.com,
/// five real samples, events) that was never closed and exported with empty
/// detail arrays — and proves: recovery closes/scores/marks it idempotently,
/// an exit-style close does the same without the marker, and the JSON export
/// carries the sample-derived Ping/DNS/HTTP detail.
/// </summary>
public sealed class SessionCloseRecoveryExportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-v23-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly SessionRepository _sessions;
    private readonly MeasurementWriter _writer;
    private readonly EventRepository _events;

    private static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 58, 16, TimeSpan.Zero);

    // The five samples of session 19 (gateway youtube.com), verbatim values.
    private static readonly MonitorSampleModel[] Session19Samples =
    [
        new(Base.AddMilliseconds(299), 198, 210, 0, null, 0.8384, 2146.8319, true, true, true, true),
        new(Base.AddSeconds(5.550), 232, 233, 0, 23, 0.6629, 2182.5799, true, true, true, true),
        new(Base.AddSeconds(10.800), 200, 201, 0, 32, 0.6761, 1980.9411, true, true, true, true),
        new(Base.AddSeconds(16.052), 218, 210, 0, 9, 0.6293, 2056.8851, true, true, true, true),
        new(Base.AddSeconds(21.303), 207, 207, 0, 3, 0.8295, 2123.6643, true, true, true, true),
    ];

    public SessionCloseRecoveryExportTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _sessions = new SessionRepository(_db);
        _writer = new MeasurementWriter(_db);
        _events = new EventRepository(_db);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private async Task<long> SeedOrphanedMonitorSessionAsync()
    {
        var id = await _sessions.CreateSessionAsync("Monitor 2026-11-20 16:28", "monitor", "Gateway: youtube.com");
        foreach (var sample in Session19Samples)
            await _writer.SaveMonitorSampleAsync(id, sample);
        await _events.RecordAsync(new NetworkEvent(Session19Samples[^1].Timestamp,
            EventCategory.Jitter, EventSeverity.Warning, "internet",
            "Jitter 32 ms crossed the 30 ms threshold.", "Jitter 32 ms crossed the 30 ms threshold.", id));
        return id;
    }

    [Fact]
    public async Task Recovery_closes_orphaned_session_scored_and_marked_and_leaves_closed_untouched()
    {
        var orphan = await SeedOrphanedMonitorSessionAsync();

        var closedId = await _sessions.CreateSessionAsync("already closed", "diagnostic", null);
        await _writer.SaveMonitorSampleAsync(closedId,
            new MonitorSampleModel(Base, 5, 10, 0, 1, 10, 100, true, true, true, true));
        await _sessions.CompleteSessionAsync(closedId, 42, "done");
        var closedBefore = await _sessions.GetSessionDetailAsync(closedId);
        Assert.NotNull(closedBefore);

        var recovered = await _sessions.CloseOpenSessionsAsync(markRecovered: true);
        Assert.Equal(1, recovered);

        var detail = await _sessions.GetSessionDetailAsync(orphan);
        Assert.NotNull(detail);
        // EndedAt = last sample/event timestamp, NOT the recovery wall-clock time.
        Assert.Equal(Session19Samples[^1].Timestamp, detail!.Session.EndedAt);
        Assert.NotNull(detail.Session.QualityScore);
        Assert.InRange(detail.Session.QualityScore!.Value, 0, 100);
        Assert.Contains("[Recovered]", detail.Session.Notes);
        Assert.Contains("Gateway: youtube.com", detail.Session.Notes);

        // The already-closed session is untouched.
        var closedAfter = await _sessions.GetSessionDetailAsync(closedId);
        Assert.Equal(42, closedAfter!.Session.QualityScore);
        Assert.Equal("done", closedAfter.Session.Notes);
        Assert.Equal(closedBefore!.Session.EndedAt, closedAfter.Session.EndedAt);

        // Idempotent: a second recovery closes nothing and changes nothing.
        Assert.Equal(0, await _sessions.CloseOpenSessionsAsync(markRecovered: true));
        var again = await _sessions.GetSessionDetailAsync(orphan);
        Assert.Equal(detail.Session.EndedAt, again!.Session.EndedAt);
        Assert.Equal(detail.Session.QualityScore, again.Session.QualityScore);
    }

    [Fact]
    public async Task ExitClose_closes_open_session_without_recovered_marker()
    {
        var orphan = await SeedOrphanedMonitorSessionAsync();

        var closed = await _sessions.CloseOpenSessionsAsync(markRecovered: false);
        Assert.Equal(1, closed);

        var detail = await _sessions.GetSessionDetailAsync(orphan);
        Assert.NotNull(detail);
        Assert.Equal(Session19Samples[^1].Timestamp, detail!.Session.EndedAt);
        Assert.NotNull(detail.Session.QualityScore);
        Assert.Equal("Gateway: youtube.com", detail.Session.Notes);
        Assert.DoesNotContain("[Recovered]", detail.Session.Notes ?? "");
    }

    [Fact]
    public async Task Export_monitor_session_carries_sample_derived_ping_dns_http_detail()
    {
        var orphan = await SeedOrphanedMonitorSessionAsync();
        await _sessions.CloseOpenSessionsAsync(markRecovered: true);

        var exportPath = Path.Combine(_root, "session.json");
        await _sessions.ExportSessionAsync(orphan, exportPath);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(exportPath));
        var root = doc.RootElement;

        var session = root.GetProperty("Session");
        Assert.False(session.GetProperty("EndedAt").ValueKind is JsonValueKind.Null, "EndedAt populated after recovery");
        Assert.False(session.GetProperty("QualityScore").ValueKind is JsonValueKind.Null, "QualityScore populated after recovery");

        var pings = root.GetProperty("PingResults");
        Assert.Equal(5, pings.GetArrayLength());
        Assert.Equal("youtube.com", pings[0].GetProperty("Target").GetString());
        Assert.Equal(198, pings[0].GetProperty("Statistics").GetProperty("AverageMs").GetDouble());
        Assert.Equal(Session19Samples[0].Timestamp, pings[0].GetProperty("CreatedAt").GetDateTimeOffset());
        Assert.Equal(207, pings[4].GetProperty("Statistics").GetProperty("AverageMs").GetDouble());

        var dns = root.GetProperty("DnsResults");
        Assert.Equal(5, dns.GetArrayLength());
        Assert.Equal(0.8384, dns[0].GetProperty("ElapsedMs").GetDouble());
        Assert.True(dns[0].GetProperty("Success").GetBoolean());

        var http = root.GetProperty("HttpResults");
        Assert.Equal(5, http.GetArrayLength());
        Assert.Equal(2146.8319, http[0].GetProperty("TotalMs").GetDouble());
        Assert.True(http[0].GetProperty("Success").GetBoolean());

        // No recorded source exists for these in a monitor session: they stay empty.
        Assert.Equal(0, root.GetProperty("Traceroutes").GetArrayLength());
        Assert.Equal(0, root.GetProperty("PortResults").GetArrayLength());
        Assert.Equal(0, root.GetProperty("LanHosts").GetArrayLength());
        Assert.Equal(5, root.GetProperty("MonitorSamples").GetArrayLength());
    }

    [Fact]
    public async Task CompleteSession_on_an_already_closed_session_is_a_noop()
    {
        var id = await _sessions.CreateSessionAsync("close once", "monitor", "Gateway: youtube.com");
        await _writer.SaveMonitorSampleAsync(id,
            new MonitorSampleModel(Base, 5, 10, 0, 1, 10, 100, true, true, true, true));
        await _sessions.CompleteSessionAsync(id, 80, "first close");
        var first = await _sessions.GetSessionDetailAsync(id);

        await _sessions.CompleteSessionAsync(id, 10, "second close must not win");
        var second = await _sessions.GetSessionDetailAsync(id);
        Assert.Equal(80, second!.Session.QualityScore);
        Assert.Equal("first close", second.Session.Notes);
        Assert.Equal(first!.Session.EndedAt, second.Session.EndedAt);
    }
}
