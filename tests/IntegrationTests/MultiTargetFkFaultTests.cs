using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Monitoring;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>
/// v2.8.0 bug-museum item 26 — the owner-reported installed-2.7.0 fault
/// "Multi-target monitor fault: SQLite Error 19: 'FOREIGN KEY constraint
/// failed'." while the multi-target grid itself showed live targets fine.
///
/// Root cause (proven by <see cref="MultiTargetFkFault_Sessionless_event_records_with_null_session"/>
/// failing on the pre-fix code): every event a <see cref="MultiTargetMonitor"/>
/// records — tracker Down/recovery alerts, outage-correlator events and
/// anomaly records — is built WITHOUT a session (NetworkEvent.SessionId is
/// null; the multi-target monitor owns no session, unlike MonitoringEngine
/// which stamps its session id on every event it records). The schema
/// allows that: network_events.session_id is nullable with ON DELETE SET
/// NULL. But EventRepository.RecordAsync substituted session id 0 for a
/// missing session, and no sessions row with id 0 exists, so with
/// PRAGMA foreign_keys=ON every sessionless record threw SqliteException
/// 19, surfaced through the monitor's Faulted event as the grid's fault
/// text. The fix records NULL for a sessionless event.
///
/// These tests run the REAL monitor (targets supplied exactly the way the
/// GUI supplies them — AppSettings.MonitorTargets via StartAsync(settings))
/// against the REAL EventRepository on a REAL SQLite file, and read the
/// persisted rows back through EventRepository.QueryAsync — the same
/// read-back the dashboard seed and the history/event views use.
/// </summary>
public sealed class MultiTargetFkFaultTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ndsp-mtfk-" + Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly EventRepository _events;

    public MultiTargetFkFaultTests()
    {
        Directory.CreateDirectory(_root);
        _db = new Database(Path.Combine(_root, "data.db"), NullLogger<Database>.Instance);
        _db.InitializeAsync().GetAwaiter().GetResult();
        _events = new EventRepository(_db);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakePing : IPingService
    {
        public HashSet<string> DownHosts { get; } = [];

        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default)
            => PingOnceAsync(target, timeoutMs, ct);

        public Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            var received = DownHosts.Contains(target) ? 0 : 1;
            var stats = new PingStatistics(target, 1, received, received == 0 ? 100 : 0,
                received == 0 ? null : 25.0, received == 0 ? null : 25.0,
                received == 0 ? null : 25.0, received == 0 ? null : 25.0,
                null, null, EndpointFamily.Unknown);
            return Task.FromResult(new PingResult(target, [], stats, DateTimeOffset.UtcNow));
        }

        public async IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested) yield return await PingOnceAsync(target, timeoutMs, ct);
        }

        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(!DownHosts.Contains(target));
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, true, 0, 0, 0, 1, 42, 200,
                "OK", 10, null, null, null, null,
                new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));

        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    [Fact]
    public async Task MultiTargetFkFault_Sessionless_event_records_with_null_session()
    {
        // Exactly the shape MultiTargetMonitor records: a tracker alert for a
        // UI-created target — no session id.
        var alert = new NetworkEvent(DateTimeOffset.UtcNow, EventCategory.Connectivity,
            EventSeverity.Critical, "google.com", "Target 'google.com' is down.", "Target 'google.com' is down.");
        Assert.Null(alert.SessionId);

        await _events.RecordAsync(alert); // pre-fix: SqliteException 19 (FK, session_id=0)

        var readBack = await _events.QueryAsync(null, null, null, null, "google.com");
        var row = Assert.Single(readBack);
        Assert.Equal("google.com", row.Target);
        Assert.Null(row.SessionId);
    }

    [Fact]
    public async Task MultiTargetFkFault_Monitor_alert_for_ui_created_target_persists_and_reads_back()
    {
        var ping = new FakePing();
        ping.DownHosts.Add("downhost.example");
        var faults = new List<Exception>();
        var monitor = new MultiTargetMonitor(ping, new FakeHttp(), _events);
        monitor.Faulted += (_, ex) => { lock (faults) faults.Add(ex); };

        // The GUI path: targets come from AppSettings.MonitorTargets and the
        // monitor is started from the settings object.
        var settings = new AppSettings
        {
            MultiTargetEnabled = true,
            MultiTargetIntervalSeconds = 1,
            LatencyWarningMs = 150,
            MonitorTargets =
            [
                new MonitorTarget { Name = "downhost", Host = "downhost.example", Group = "g", Kind = MonitorTargetKind.Ping },
                new MonitorTarget { Name = "uphost", Host = "uphost.example", Group = "g", Kind = MonitorTargetKind.Ping }
            ]
        };
        await monitor.StartAsync(settings);
        try
        {
            // Wait until the down alert has been persisted (poll the read-back
            // path instead of sleeping a fixed duration).
            var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            IReadOnlyList<NetworkEvent> rows = [];
            while (DateTimeOffset.UtcNow < deadline)
            {
                rows = await _events.QueryAsync(null, null, null, null, "downhost");
                if (rows.Count > 0) break;
                await Task.Delay(200);
            }
            Assert.Single(rows);
            Assert.Equal(EventSeverity.Critical, rows[0].Severity);
            Assert.Null(rows[0].SessionId);
        }
        finally
        {
            await monitor.StopAsync();
        }
        lock (faults) Assert.Empty(faults); // no "Multi-target monitor fault" may be raised
    }

    [Fact]
    public async Task MultiTargetFkFault_Event_with_real_session_still_records_that_session()
    {
        // The MonitoringEngine path must not regress: an event stamped with a
        // real session id keeps it.
        var sessions = new SessionRepository(_db);
        var sessionId = await sessions.CreateSessionAsync("monitor", "monitor", null);
        var alert = new NetworkEvent(DateTimeOffset.UtcNow, EventCategory.Connectivity,
            EventSeverity.Critical, "gateway", "Gateway is down.", "Gateway is down.", sessionId);

        await _events.RecordAsync(alert);

        var readBack = await _events.QueryAsync(null, null, null, null, "gateway");
        var row = Assert.Single(readBack);
        Assert.Equal(sessionId, row.SessionId);
    }
}
