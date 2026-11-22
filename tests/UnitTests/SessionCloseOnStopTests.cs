using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.3.0 (Task 2a): stopping the monitoring engine closes its session —
/// EndedAt set by the store, QualityScore computed by QualityScorer from the
/// session's samples — no matter which caller stops the engine. Before this,
/// only MonitoringViewModel.StopAsync completed the session, so app exit and
/// other stop paths left sessions open forever (session_19.json).
/// </summary>
public sealed class SessionCloseOnStopTests
{
    private static PingResult OkPing(string target, double avgMs = 20) => new(
        target, [], new PingStatistics(target, 1, 1, 0, avgMs, avgMs, avgMs, avgMs, null, null, EndpointFamily.Unknown),
        DateTimeOffset.UtcNow);

    private sealed class FakePing : IPingService
    {
        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            PingOnceAsync(target, timeoutMs, ct);
        public async Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            await Task.Delay(5, ct);
            return OkPing(target);
        }
        public async IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested) yield return await PingOnceAsync(target, timeoutMs, ct);
        }
        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeDns : IDnsService
    {
        public Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "System", true, 5.0, ["1.2.3.4"], null, DateTimeOffset.UtcNow));
        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);
        public Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, true, 1, 1, 1, 10, 50, 200, "OK", 10, null,
                null, null, null, new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));
        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    private sealed class ListPersistence : IMeasurementPersistence
    {
        public List<MonitorSampleModel> Samples { get; } = [];
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample)
        {
            lock (Samples) Samples.Add(sample);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopRecorder : IEventRecorder
    {
        public event EventHandler<NetworkEvent>? EventRecorded { add { } remove { } }
        public Task RecordAsync(NetworkEvent e) => Task.CompletedTask;
    }

    /// <summary>In-memory session store sharing the persistence fake's sample list,
    /// so the engine's close reads back exactly what its loop flushed.</summary>
    private sealed class FakeStore : ISessionStore
    {
        private readonly ListPersistence _persistence;
        public FakeStore(ListPersistence persistence) => _persistence = persistence;
        public List<(long Id, int? Score, string? Notes)> Completions { get; } = [];
        private bool _ended;

        public Task<long> CreateSessionAsync(string name, string type, string? notes) => Task.FromResult(99L);
        public Task CompleteSessionAsync(long sessionId, int? qualityScore, string? notes)
        {
            Completions.Add((sessionId, qualityScore, notes));
            _ended = true;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<SessionSummary>> ListSessionsAsync(SessionFilter filter) =>
            Task.FromResult<IReadOnlyList<SessionSummary>>([]);
        public Task<SessionDetail?> GetSessionDetailAsync(long sessionId)
        {
            MonitorSampleModel[] samples;
            lock (_persistence.Samples) samples = _persistence.Samples.ToArray();
            var session = new DiagnosticSession(sessionId, "Monitor test", "monitor",
                DateTimeOffset.UtcNow.AddMinutes(-1), _ended ? DateTimeOffset.UtcNow : null, "Gateway: youtube.com", null);
            return Task.FromResult<SessionDetail?>(new SessionDetail(session, [], [], [], [], [], [],
                null, null, samples, [], null));
        }
        public Task DeleteSessionsAsync(IReadOnlyList<long> sessionIds) => Task.CompletedTask;
        public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff) => Task.FromResult(0);
        public Task<string> ExportSessionAsync(long sessionId, string filePath) => Task.FromResult(filePath);
        public Task<long> ImportSessionAsync(string filePath) => Task.FromResult(0L);
        public Task<string> BackupDatabaseAsync(string destinationPath) => Task.FromResult(destinationPath);
    }

    [Fact]
    public async Task StopAsync_closes_the_session_with_a_quality_score()
    {
        var persistence = new ListPersistence();
        var store = new FakeStore(persistence);
        var engine = new MonitoringEngine(new FakePing(), new FakeDns(), new FakeHttp(),
            new NoopRecorder(), persistence, store);

        await engine.StartAsync("youtube.com", 1, 5000, 100, 5000, sessionId: 99);
        try
        {
            // Wait until the loop has produced at least one sample.
            for (var i = 0; i < 50; i++)
            {
                int count;
                lock (persistence.Samples) count = persistence.Samples.Count;
                if (count >= 1) break;
                await Task.Delay(100);
            }
        }
        finally
        {
            await engine.StopAsync();
        }

        var completion = Assert.Single(store.Completions);
        Assert.Equal(99, completion.Id);
        Assert.NotNull(completion.Score);
        Assert.InRange(completion.Score!.Value, 0, 100);
        // The close notes carry every probe target so export can attribute the
        // per-sample measurements (Task 2b).
        Assert.Contains("Gateway: youtube.com", completion.Notes);
        Assert.Contains("DNS: cloudflare.com", completion.Notes);
        Assert.Contains("HTTP: https://www.cloudflare.com", completion.Notes);

        // Stopping again must not close the session a second time.
        await engine.StopAsync();
        Assert.Single(store.Completions);
    }

    [Fact]
    public async Task Engine_without_a_session_store_still_stops_cleanly()
    {
        var persistence = new ListPersistence();
        var engine = new MonitoringEngine(new FakePing(), new FakeDns(), new FakeHttp(),
            new NoopRecorder(), persistence);
        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 7);
        await Task.Delay(300);
        await engine.StopAsync();
        Assert.Equal(MonitoringState.Stopped, engine.State);
    }
}
