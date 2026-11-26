using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using Xunit;

namespace UnitTests;

/// <summary>v1.5.1 monitoring-engine hardening: persistence/subscriber faults never stop the
/// loop, faults are surfaced, pause/resume/stop are correct, and the loop survives a blocked probe.</summary>
public sealed class MonitoringEngineTests
{
    private static PingResult OkPing(string target, double avgMs = 10) => new(
        target, [], new PingStatistics(target, 1, 1, 0, avgMs, avgMs, avgMs, avgMs, null, null, EndpointFamily.Unknown),
        DateTimeOffset.UtcNow);

    private sealed class FakePing : IPingService
    {
        public bool BlockUntilCancelled;
        public int Calls;
        public double AverageMs = 10;

        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            PingOnceAsync(target, timeoutMs, ct);

        public async Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            if (BlockUntilCancelled)
                await Task.Delay(Timeout.InfiniteTimeSpan, ct); // simulates a hung probe
            await Task.Delay(5, ct);
            return OkPing(target, AverageMs);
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
            Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "System", true, 1.0, ["1.2.3.4"], null, DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);

        public Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default) =>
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

    private sealed class CountingPersistence : IMeasurementPersistence
    {
        public int Saved;
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample) =>
            Task.FromResult(Interlocked.Increment(ref Saved));
    }

    /// <summary>Counts batch calls as well as samples: proves the engine flushes in batches.</summary>
    private sealed class BatchCountingPersistence : IMeasurementPersistence
    {
        public int Saved;
        public int Batches;
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample)
        {
            Interlocked.Increment(ref Saved);
            return Task.CompletedTask;
        }
        public Task SaveSamplesAsync(long sessionId, IEnumerable<MonitorSampleModel> samples)
        {
            Interlocked.Increment(ref Batches);
            Interlocked.Add(ref Saved, samples.Count());
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingPersistence : IMeasurementPersistence
    {
        public int Attempts;
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample)
        {
            Interlocked.Increment(ref Attempts);
            throw new InvalidOperationException("persistence boom");
        }
    }

    private sealed class CountingRecorder : IEventRecorder
    {
        public int Recorded;
        public event EventHandler<NetworkEvent>? EventRecorded { add { } remove { } }
        public Task RecordAsync(NetworkEvent e) => Task.FromResult(Interlocked.Increment(ref Recorded));
    }

    private sealed class ThrowingRecorder : IEventRecorder
    {
        public int Attempts;
        public event EventHandler<NetworkEvent>? EventRecorded { add { } remove { } }
        public Task RecordAsync(NetworkEvent e)
        {
            Interlocked.Increment(ref Attempts);
            throw new InvalidOperationException("recorder boom");
        }
    }

    private static MonitoringEngine CreateEngine(IPingService ping, IMeasurementPersistence persistence, IEventRecorder recorder) =>
        new(ping, new FakeDns(), new FakeHttp(), recorder, persistence);

    /// <summary>Polls an observable condition instead of sleeping a fixed duration:
    /// fixed sleeps race the engine's thread-pool continuations on loaded CI runners
    /// (the loop needs several hops per sample, a sleep needs one), which made
    /// count-after-delay assertions flaky. The timeout is generous on purpose —
    /// the condition, not the clock, decides when the test proceeds.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMs = 30_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                Assert.Fail($"Timed out after {timeoutMs} ms waiting for: {because}");
            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task Persistence_failure_does_not_stop_the_loop_and_raises_faulted()
    {
        var ping = new FakePing();
        var persistence = new ThrowingPersistence();
        var engine = CreateEngine(ping, persistence, new CountingRecorder());
        var faults = new List<Exception>();
        var samples = new List<MonitorSampleModel>();
        engine.Faulted += (_, e) => faults.Add(e);
        engine.SampleCollected += (_, s) => samples.Add(s);

        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 1);
        try
        {
            // Poll-based (v2.8.0 de-flake, same pattern as 8922b45): was a
            // fixed Task.Delay(2800) followed by count asserts.
            await WaitUntilAsync(() => samples.Count >= 2, "samples keep flowing despite persistence failure");
            Assert.Equal(MonitoringState.Running, engine.State);   // loop is alive
        }
        finally
        {
            await engine.StopAsync();
        }
        // Samples are buffered and flushed in batches (10 samples / 5 s / on stop),
        // so the persistence failure only surfaces when the buffered batch flushes.
        Assert.True(persistence.Attempts >= 1, "loop attempted persistence");
        Assert.True(faults.Count >= 1, "fault surfaced");
        Assert.All(faults, f => Assert.IsType<InvalidOperationException>(f));
        Assert.Equal(MonitoringState.Stopped, engine.State);
    }

    [Fact]
    public async Task Event_recorder_failure_is_surfaced_and_loop_continues()
    {
        var ping = new FakePing { AverageMs = 500 };              // crosses the latency warning on sample #1
        var recorder = new ThrowingRecorder();
        var engine = CreateEngine(ping, new CountingPersistence(), recorder);
        var faults = 0;
        engine.Faulted += (_, _) => Interlocked.Increment(ref faults);

        await engine.StartAsync(null, 1, latencyWarningMs: 100, lossWarningPercent: 100, jitterWarningMs: 5000, sessionId: 1);
        try
        {
            // Poll-based (v2.8.0 de-flake, same pattern as 8922b45): was a
            // fixed Task.Delay(2600) followed by count asserts.
            await WaitUntilAsync(() => recorder.Attempts >= 1 && faults >= 1,
                "recorder was invoked for the threshold alert and its failure surfaced through Faulted");
            Assert.Equal(MonitoringState.Running, engine.State);  // loop survived
        }
        finally
        {
            await engine.StopAsync();
        }
    }

    [Fact]
    public async Task Happy_path_persists_and_records_samples()
    {
        var persistence = new CountingPersistence();
        var recorder = new CountingRecorder();
        var engine = CreateEngine(new FakePing(), persistence, recorder);
        var samples = new List<MonitorSampleModel>();
        engine.SampleCollected += (_, s) => samples.Add(s);
        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 42);
        try
        {
            // Poll-based (v2.8.0 de-flake, same pattern as 8922b45): was a
            // fixed Task.Delay(2000) followed by a count assert.
            await WaitUntilAsync(() => samples.Count >= 1, "samples are collected");
        }
        finally
        {
            await engine.StopAsync();
        }
        // Buffered samples are flushed on stop (10 samples / 5 s / on stop).
        Assert.True(persistence.Saved >= 1, "samples are persisted");
        Assert.Equal(samples.Count, persistence.Saved);
        Assert.Equal(MonitoringState.Stopped, engine.State);
    }

    [Fact]
    public async Task Samples_are_persisted_in_batches_and_flushed_on_stop()
    {
        var persistence = new BatchCountingPersistence();
        var engine = CreateEngine(new FakePing(), persistence, new CountingRecorder());
        var samples = new List<MonitorSampleModel>();
        engine.SampleCollected += (_, s) => samples.Add(s);
        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 7);
        try
        {
            // Deterministic wait (was a fixed Task.Delay(2500) followed by a
            // count assert — that flaked on Windows CI run #126: under
            // full-suite parallel load the loop fell a full 1 s cycle behind
            // and only 0–1 samples had arrived at the deadline). The batching
            // invariants stay sound whenever the poll succeeds: samples arrive
            // ~1 s apart, so the oldest pending sample is ~1 s old (below the
            // 5 s batch max-age) and the count is far below the batch size of
            // 10 — no size- or age-triggered flush can have fired yet.
            await WaitUntilAsync(() => samples.Count >= 2, "several samples were collected");
            Assert.True(samples.Count < 10, "still below the batch size, so no flush is due");
            Assert.Equal(0, persistence.Batches);
            Assert.Equal(0, persistence.Saved);
        }
        finally
        {
            await engine.StopAsync();
        }
        // The stop flushed the buffered tail in exactly one batch, and every
        // collected sample reached the store (the loop has fully stopped at
        // this point, so samples.Count is final).
        Assert.Equal(1, persistence.Batches);
        Assert.Equal(samples.Count, persistence.Saved);
    }

    [Fact]
    public async Task StopAsync_completes_while_a_probe_is_blocked()
    {
        var ping = new FakePing { BlockUntilCancelled = true };
        var engine = CreateEngine(ping, new CountingPersistence(), new CountingRecorder());
        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 1);
        // Poll-based (v2.8.0 de-flake): was a fixed Task.Delay(400) hoping the
        // loop had entered the blocked probe; wait until it observably has.
        await WaitUntilAsync(() => ping.Calls >= 1, "the loop entered the blocked probe");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await engine.StopAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), "StopAsync cancelled the hung probe promptly");
        Assert.Equal(MonitoringState.Stopped, engine.State);
    }

    [Fact]
    public async Task Pause_resume_and_state_transitions_fire_outside_the_lock()
    {
        var engine = CreateEngine(new FakePing(), new CountingPersistence(), new CountingRecorder());
        var states = new List<MonitoringState>();
        engine.StateChanged += (_, s) => states.Add(s);

        Assert.Equal(MonitoringState.Stopped, engine.State);
        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 1);
        Assert.Equal(MonitoringState.Running, engine.State);
        engine.Pause();
        Assert.Equal(MonitoringState.Paused, engine.State);
        engine.Resume();
        Assert.Equal(MonitoringState.Running, engine.State);
        await engine.StopAsync();
        Assert.Equal(MonitoringState.Stopped, engine.State);

        Assert.Contains(MonitoringState.Running, states);
        Assert.Contains(MonitoringState.Paused, states);
        Assert.Contains(MonitoringState.Stopped, states);
    }

    [Fact]
    public void ProbeTargets_are_normalized_against_bad_settings()
    {
        var normalized = ProbeTargets.Normalized(new ProbeTargets
        {
            InternetHost = "not a host!",
            DnsName = "example.com",
            HttpUrl = "ftp://nope"
        });
        Assert.Equal("1.1.1.1", normalized.InternetHost);
        Assert.Equal("example.com", normalized.DnsName);
        Assert.Equal("https://www.cloudflare.com", normalized.HttpUrl);

        Assert.Equal(ProbeTargets.Defaults.InternetHost, ProbeTargets.Normalized(null).InternetHost);
        Assert.Equal("9.9.9.9", ProbeTargets.Normalized(new ProbeTargets { InternetHost = "9.9.9.9" }).InternetHost);
    }
}
