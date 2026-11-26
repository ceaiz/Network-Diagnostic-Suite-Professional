using System.Net;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>v2.3.0 (Task 3, swallowed-exception sweep): the failures that used
/// to vanish now surface — engine probe-service exceptions through Faulted
/// (which both hosts record in the diagnostics log).</summary>
public sealed class SilentFailureSweepTests
{
    // ── MonitoringEngine: a throwing probe service ─────────────────────────

    private sealed class ThrowingPing : IPingService
    {
        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            throw new InvalidOperationException("ping service boom");

        public Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            throw new InvalidOperationException("ping service boom");

        public async IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class FakeDns : IDnsService
    {
        public Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "System", true, 1.0, ["1.2.3.4"], null, DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);

        public Task<string?> ReverseLookupAsync(IPAddress address, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class FakeHttp : IHttpProbeService
    {
        public Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new HttpProbeResultModel(target, true, 0, 0, 0, 1, 2, 200, "OK", 10, null,
                null, null, null, new Dictionary<string, string>(), null, DateTimeOffset.UtcNow));

        public Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new TlsCertificateInfo(host, true, null, null, null, null, null, null, [], null));
    }

    private sealed class NoopRecorder : IEventRecorder
    {
        public Task RecordAsync(NetworkEvent e) => Task.CompletedTask;
        public event EventHandler<NetworkEvent>? EventRecorded
        {
            add { }
            remove { }
        }
    }

    private sealed class NoopPersistence : IMeasurementPersistence
    {
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample) => Task.CompletedTask;
    }

    [Fact]
    public async Task Engine_ThrowingProbeService_SurfacesFaultAndStillSamples()
    {
        var engine = new MonitoringEngine(new ThrowingPing(), new FakeDns(), new FakeHttp(),
            new NoopRecorder(), new NoopPersistence());
        var faults = new List<Exception>();
        var samples = new List<MonitorSampleModel>();
        engine.Faulted += (_, ex) => { lock (faults) faults.Add(ex); };
        engine.SampleCollected += (_, s) => { lock (samples) samples.Add(s); };

        await engine.StartAsync("192.168.1.1", 1, 100, 5, 50, sessionId: 1);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                lock (samples) { if (samples.Count >= 1) break; }
                await Task.Delay(50);
            }
            lock (samples)
            {
                Assert.NotEmpty(samples);
                // The throwing ping degrades to a down reading, as before…
                Assert.False(samples[0].InternetUp);
                Assert.False(samples[0].GatewayUp);
            }
            // …but the exception itself is now surfaced, not swallowed.
            lock (faults)
            {
                Assert.NotEmpty(faults);
                Assert.All(faults, f => Assert.IsType<InvalidOperationException>(f));
            }
        }
        finally
        {
            await engine.StopAsync();
        }
    }
}
