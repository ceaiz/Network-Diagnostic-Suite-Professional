using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.8.0 (item 26) — the BUG MUSEUM: one explicitly-named permanent
/// regression test per owner-reported defect, so a future failure names the
/// defect it resurrects instead of an anonymous utility. Mapping:
///
///   BugMuseum_ClockAxisMismatch_*        → 2.7.0 report: Live Monitoring chart
///     axis disagreed with the Windows clock by the UTC offset (UTC OADates
///     labelled as wall-clock). Full suite: TimestampPolicyTests.
///   BugMuseum_MultiTargetInput_*         → 2.7.0 report: multi-target entries
///     typed into Settings broke the monitor/grid. Full suite:
///     TargetHostValidatorTests + MultiTargetApplyTests.
///   BugMuseum_TrafficSilentDeath_*       → 2.7.0/2.7.1 report: Live Traffic
///     died silently — one bad packet faulted the capture loop, IsRunning
///     stayed true, the Inspector sat empty with no error. Full suite:
///     PacketIngestGuardTests + LiveCaptureIngestTests.
///   BugMuseum_ToolsSilentFailure_*       → 2.7.0/2.7.1 report: the Tools
///     section died silently (failures swallowed, section blank). Full
///     suites: SilentFailureSweepTests (service-failure surfacing contract)
///     and ToolsSmokeTests in GuiPerformanceTests (every tool's command
///     executed against the real composition).
///   2.8.0 additions already carry defect names: MultiTargetFkFaultTests
///     (IntegrationTests — "SQLite Error 19: FOREIGN KEY constraint failed")
///     and GaugeAxisTests (GuiPerformanceTests — "Date axis must have a
///     ITickGenerator" breaking gauge charts).
///
/// These tests pin the EXACT defect scenarios in miniature; the full suites
/// above keep the detailed assertions.
/// </summary>
public sealed class BugMuseumTests
{
    [Fact]
    public void BugMuseum_ClockAxisMismatch_AxisValueIsWallClockNotUtc()
    {
        // Tehran (+03:30, no DST): 09:00 UTC is 12:30 on the owner's clock.
        var zone = TimeZoneInfo.CreateCustomTimeZone(
            "Test/Plus0330", TimeSpan.FromMinutes(210), "Test +03:30", "Test +03:30");
        var utc = new DateTimeOffset(2026, 6, 15, 9, 0, 0, TimeSpan.Zero);

        var axisValue = TimestampPolicy.ToAxisValue(utc, zone);

        // The axis value must decode (as a naive DateTime, the way ScottPlot
        // labels it) to the WALL-CLOCK time 12:30 — pre-fix it decoded to
        // 09:00, three and a half hours behind the system clock.
        Assert.Equal(new DateTime(2026, 6, 15, 12, 30, 0),
            DateTime.FromOADate(axisValue));
        Assert.Equal(TimestampPolicy.ToWallClock(utc, zone),
            DateTime.FromOADate(axisValue));
    }

    [Fact]
    public void BugMuseum_MultiTargetInput_BadHostIsRejectedBeforeItReachesTheMonitor()
    {
        // The exact class of input that broke the grid: free text with spaces
        // and punctuation must be rejected at validation, while the owner's
        // real targets (hostnames and IPs) pass.
        Assert.False(TargetHostValidator.Validate("not a host!").IsValid);
        Assert.False(TargetHostValidator.Validate("").IsValid);
        Assert.True(TargetHostValidator.Validate("google.com").IsValid);
        Assert.True(TargetHostValidator.Validate("192.168.1.1").IsValid);
    }

    [Fact]
    public void BugMuseum_TrafficSilentDeath_OneBadPacketCannotKillCapture()
    {
        var guard = new PacketIngestGuard();

        // One throwing packet: contained, counted, capture continues.
        Assert.True(guard.TryRun(() => throw new InvalidOperationException("bad frame")));
        Assert.Equal(1, guard.TotalErrors);
        Assert.NotNull(guard.FirstError);

        // A good packet resets the consecutive counter — intermittent bad
        // frames never accumulate into a stop.
        Assert.True(guard.TryRun(() => { }));
        Assert.Equal(0, guard.ConsecutiveErrors);

        // Only a sustained run of failures stops capture — and it stops
        // VISIBLY (TryRun returns false so the caller surfaces the error),
        // never silently with IsRunning stuck true.
        var last = true;
        for (var i = 0; i < PacketIngestGuard.MaxConsecutiveErrors; i++)
            last = guard.TryRun(() => throw new FormatException("sustained bad frames"));
        Assert.False(last);
        Assert.Equal(PacketIngestGuard.MaxConsecutiveErrors, guard.ConsecutiveErrors);
    }

    private sealed class ThrowingPing : IPingService
    {
        public Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default) =>
            throw new InvalidOperationException("tool probe boom");
        public Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default) =>
            throw new InvalidOperationException("tool probe boom");
        public async IAsyncEnumerable<PingResult> PingContinuousAsync(string target, int timeoutMs, int intervalMs,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        { await Task.CompletedTask; yield break; }
        public Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FakeDns : IDnsService
    {
        public Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult(new DnsAnswer(name, recordType, resolver ?? "System", true, 1.0, ["1.2.3.4"], null, DateTimeOffset.UtcNow));
        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DnsAnswer>>([]);
        public Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default) => Task.FromResult<string?>(null);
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
        public event EventHandler<NetworkEvent>? EventRecorded { add { } remove { } }
        public Task RecordAsync(NetworkEvent e) => Task.CompletedTask;
    }

    private sealed class NoopPersistence : IMeasurementPersistence
    {
        public Task SaveMonitorSampleAsync(long sessionId, MonitorSampleModel sample) => Task.CompletedTask;
    }

    [Fact]
    public async Task BugMuseum_ToolsSilentFailure_ThrowingProbeSurfacesFaultInsteadOfVanishing()
    {
        // The silent-failure contract the Tools death violated: a probe
        // service that throws must surface through Faulted (which the hosts
        // log and show), and the loop must keep running — never a blank,
        // silent section.
        var engine = new MonitoringEngine(new ThrowingPing(), new FakeDns(), new FakeHttp(),
            new NoopRecorder(), new NoopPersistence());
        var faults = 0;
        engine.Faulted += (_, _) => Interlocked.Increment(ref faults);

        await engine.StartAsync(null, 1, 5000, 100, 5000, sessionId: 1);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (faults < 1 && sw.ElapsedMilliseconds < 30_000)
                await Task.Delay(25);
            Assert.True(faults >= 1, "the probe failure surfaced through Faulted");
            Assert.Equal(MonitoringState.Running, engine.State);
        }
        finally
        {
            await engine.StopAsync();
        }
    }
}
