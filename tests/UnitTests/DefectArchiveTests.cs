using System.Net;
using NetworkDiagnostic.UnitTests;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.8.0 (item 26) — the DEFECT ARCHIVE: one explicitly-named permanent
/// regression test per owner-reported defect, so a future failure names the
/// defect it resurrects instead of an anonymous utility. Mapping:
///
///   DefectArchive_ClockAxisMismatch_*        → 2.7.0 report: Live Monitoring chart
///     axis disagreed with the Windows clock by the UTC offset (UTC OADates
///     labelled as wall-clock). Full suite: TimestampPolicyTests.
///   DefectArchive_MultiTargetInput_*         → 2.7.0 report: multi-target entries
///     typed into Settings broke the monitor/grid. Full suite:
///     TargetHostValidatorTests + MultiTargetApplyTests.
///   DefectArchive_TrafficSilentDeath_*       → 2.7.0/2.7.1 report: Live Traffic
///     died silently — one bad packet faulted the capture loop, IsRunning
///     stayed true, the Inspector sat empty with no error. Full suite:
///     PacketIngestGuardTests + LiveCaptureIngestTests.
///   DefectArchive_ToolsSilentFailure_*       → 2.7.0/2.7.1 report: the Tools
///     section died silently (failures swallowed, section blank). Full
///     suites: SilentFailureSweepTests (service-failure surfacing contract)
///     and ToolsSmokeTests in GuiPerformanceTests (every tool's command
///     executed against the real composition).
///   2.8.0 additions already carry defect names: MultiTargetFkFaultTests
///     (IntegrationTests — "SQLite Error 19: FOREIGN KEY constraint failed")
///     and GaugeAxisTests (GuiPerformanceTests — "Date axis must have a
///     ITickGenerator" breaking gauge charts).
///   DefectArchive_LiveDataStall_*            → 2.9.0 report (on 2.8.0): live
///     monitoring/traffic data sometimes never appears at all, or stops
///     after a few packets and never resumes, until the app is restarted.
///     Full suite: PipelineWatchdogTests; the WPF consume-path guards are
///     covered by TrafficEndToEndTests (GuiPerformanceTests).
///   DefectArchive_MultiSectionLag_*          → 2.9.0 report: several sections
///     running at once made the app heavy with multi-second delays.
///     Pinned by MultiSectionBudgetTests (GuiPerformanceTests): hidden
///     sections do no rendering work and the render budgets hold with
///     every section active.
///   DefectArchive_ChartNavReset_*            → 2.9.0 report: leaving the
///     running Monitoring section and returning made the charts jump /
///     reset before settling. Pinned by ChartStateRoundTripTests
///     (GuiPerformanceTests): chart kind + range survive a navigation
///     round-trip identically.
///   DefectArchive_WebTrafficDead_*           → 2.9.0 report: the web
///     dashboard's Live Traffic section showed nothing at all. Pinned by
///     WebDashboardTrafficEndToEndTests (IntegrationTests): the real
///     server + the real ingest pipeline must deliver fed packets to a
///     web client.
///
/// These tests pin the EXACT defect scenarios in miniature; the full suites
/// above keep the detailed assertions.
/// </summary>
public sealed class DefectArchiveTests
{
    [Fact]
    public void DefectArchive_ClockAxisMismatch_AxisValueIsWallClockNotUtc()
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
    public void DefectArchive_MultiTargetInput_BadHostIsRejectedBeforeItReachesTheMonitor()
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
    public void DefectArchive_TrafficSilentDeath_OneBadPacketCannotKillCapture()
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
    public async Task DefectArchive_ToolsSilentFailure_ThrowingProbeSurfacesFaultInsteadOfVanishing()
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

    // ── 2.9.0: live data dead / stalls after a few packets ─────────────

    [Fact]
    public void DefectArchive_LiveDataStall_WatchdogRestartsPipelineThatStopsAfterFivePackets()
    {
        // The owner's exact scenario in miniature: the pipeline produces
        // a handful of packets and then nothing, ever, while claiming to
        // run. Pre-2.9 nothing noticed — the section sat empty until the
        // app was restarted. The watchdog must call for a restart after
        // the stall window and raise the event the hosts log + surface.
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var watchdog = new PipelineWatchdog("Live Traffic", TimeSpan.FromSeconds(3), clock: () => now);
        PipelineStallInfo? stall = null;
        watchdog.StallDetected += (_, info) => stall = info;
        watchdog.SetRunning(true);
        watchdog.ReportProgress(5);
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        now = now.AddSeconds(3.1);
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
        Assert.NotNull(stall);
        Assert.Equal(5, stall!.LastProgressValue);
    }

    [Fact]
    public void DefectArchive_LiveDataStall_AcceleratedSoak_ListKeepsGrowingAndWatchdogNeverFires()
    {
        // A 30-minute-equivalent accelerated run through the REAL ingest
        // pipeline (LiveCaptureService.IngestFrame → decode → buffer →
        // aggregator), one virtual second per step on the watchdog's
        // fake clock: the produced counter must keep moving the whole
        // run, the buffer must hold the newest packets at the end, the
        // aggregator totals must cover every fed packet, and the
        // watchdog must never fire on a healthy pipeline. The moment
        // production stops (end of the run), the same watchdog DOES
        // call the stall — proving the silence above was health, not a
        // dead watchdog.
        using var capture = new LiveCaptureService();
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var watchdog = new PipelineWatchdog("Live Traffic", TimeSpan.FromSeconds(3), clock: () => now);
        watchdog.SetRunning(true);
        const int steps = 1800;          // 30 virtual minutes at 1 step/s
        const int framesPerStep = 10;
        long lastTotal = -1;
        for (var step = 0; step < steps; step++)
        {
            for (var i = 0; i < framesPerStep; i++)
            {
                capture.IngestFrame(
                    SoakUdpFrame("192.168.1.10", "1.1.1.1", (ushort)(40000 + (step % 1000))),
                    LinkFrameKind.Ethernet, now);
            }
            var produced = (long)capture.Buffer.Count + capture.Buffer.DroppedCount;
            Assert.True(produced > lastTotal, $"production stalled at virtual second {step}");
            lastTotal = produced;
            watchdog.ReportProgress(produced);
            Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
            now = now.AddSeconds(1);
        }
        Assert.Equal(0, watchdog.StallCount);
        Assert.Equal(steps * framesPerStep, lastTotal);
        Assert.Equal((long)(steps * framesPerStep),
            capture.Aggregator.ProcessTraffic().Sum(r => r.Packets));
        Assert.Equal(capture.Buffer.Capacity, capture.Buffer.Count); // ring is full of the newest
        var snapshot = capture.Buffer.Snapshot(1);
        Assert.Single(snapshot);
        // Production stops: the watchdog must notice within its window.
        now = now.AddSeconds(3.1);
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
        Assert.Equal(1, watchdog.StallCount);
    }

    [Fact]
    public async Task DefectArchive_LiveTrafficStall_HomeNetworkMixSoak_ThirtyMinuteEquivalent_ThenRebuildResumes()
    {
        // v2.9.1 (Item 1) acceptance soak. The 2.9.0 soak fed ONE frame
        // type (small UDP) and passed while the owner's real network
        // stalled; this run feeds a home-network mix — HTTPS bulk TCP,
        // DNS, ARP, broadcast UDP — through the REAL ingest pipeline
        // for a 30-minute-equivalent (1800 virtual seconds), with the
        // watchdog fed the LIFETIME enqueued stage counter exactly as
        // the Inspector VM feeds it. Assertions: production never
        // stalls, the watchdog never fires on the healthy pipeline,
        // every stage accounts for every frame. Then production stops
        // (the owner's scenario): the watchdog must demand a restart,
        // the session is REBUILT (fresh pipeline state), production
        // resumes, and the lifetime counter advances past the pre-stall
        // total with no further stall — the recovery 2.9.0's
        // same-instance restart could not deliver.
        using var capture = new LiveCaptureService();
        var now = new DateTimeOffset(2026, 11, 27, 15, 30, 0, TimeSpan.Zero);
        var watchdog = new PipelineWatchdog("Live Traffic", TimeSpan.FromSeconds(3), clock: () => now);
        watchdog.SetRunning(true);
        const int steps = 1800;           // 30 virtual minutes at 1 step/s
        const int framesPerStep = 20;     // 12 HTTPS + 4 DNS + 2 ARP + 2 broadcast
        long fed = 0;
        for (var step = 0; step < steps; step++)
        {
            var sport = (ushort)(40000 + (step % 5000));
            for (var i = 0; i < 12; i++)
                capture.IngestFrame(LiveTrafficPipelineTests.HttpsBulkFrame("192.168.1.10", "142.250.1.1", (ushort)(sport + i)), LinkFrameKind.Ethernet, now);
            for (var i = 0; i < 4; i++)
                capture.IngestFrame(LiveTrafficPipelineTests.DnsFrame("192.168.1.10", "1.1.1.1", (ushort)(sport + 100 + i)), LinkFrameKind.Ethernet, now);
            for (var i = 0; i < 2; i++)
                capture.IngestFrame(LiveTrafficPipelineTests.ArpFrame("192.168.1.1", "192.168.1.10"), LinkFrameKind.Ethernet, now);
            for (var i = 0; i < 2; i++)
                capture.IngestFrame(LiveTrafficPipelineTests.BroadcastUdpFrame("192.168.1.20", (ushort)(sport + 200 + i)), LinkFrameKind.Ethernet, now);
            fed += framesPerStep;
            var produced = capture.StageCounters.Enqueued;
            Assert.Equal(fed, capture.StageCounters.Captured);
            watchdog.ReportProgress(produced);
            Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
            now = now.AddSeconds(1);
        }
        Assert.Equal(0, watchdog.StallCount);
        var counters = capture.StageCounters;
        Assert.Equal(fed, counters.Decoded + counters.DecodeDropped);
        Assert.Equal(counters.Decoded, counters.Enqueued);
        Assert.Equal(counters.Decoded, counters.Aggregated);
        Assert.Equal(counters.Decoded, capture.Aggregator.ProcessTraffic().Sum(r => r.Packets));
        var preStallTotal = counters.Enqueued;

        // Production stops: the watchdog must notice within its window.
        now = now.AddSeconds(3.1);
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());

        // The TRUE rebuild, then production resumes on the fresh state.
        await capture.RestartSessionAsync("127.0.0.1");
        Assert.Equal(1, capture.SessionGeneration);
        Assert.Equal(0, capture.Buffer.Count);
        for (var step = 0; step < 30; step++)
        {
            for (var i = 0; i < framesPerStep; i++)
                capture.IngestFrame(LiveTrafficPipelineTests.DnsFrame("192.168.1.10", "1.1.1.1", (ushort)(53000 + i)), LinkFrameKind.Ethernet, now);
            watchdog.ReportProgress(capture.StageCounters.Enqueued);
            Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
            now = now.AddSeconds(1);
        }
        Assert.True(capture.StageCounters.Enqueued > preStallTotal,
            "the lifetime counter must advance past the pre-stall total after a rebuild");
        Assert.Equal(1, watchdog.StallCount); // only the deliberate stall was ever counted
    }

    // Minimal Ethernet/IPv4/UDP frame builder for the soak (same shape
    // as LiveCaptureIngestTests' builders).
    private static byte[] SoakUdpFrame(string src, string dst, ushort sport)
    {
        var udp = new byte[8 + 4];
        udp[0] = (byte)(sport >> 8); udp[1] = (byte)sport;
        udp[2] = 0; udp[3] = 53;
        udp[4] = (byte)(udp.Length >> 8); udp[5] = (byte)udp.Length;
        udp[8] = 1; udp[9] = 2; udp[10] = 3; udp[11] = 4;
        var ip = new byte[20 + udp.Length];
        ip[0] = 0x45;
        ip[2] = (byte)(ip.Length >> 8); ip[3] = (byte)ip.Length;
        ip[5] = 0x01;
        ip[8] = 64;
        ip[9] = 17;
        IPAddress.Parse(src).GetAddressBytes().CopyTo(ip, 12);
        IPAddress.Parse(dst).GetAddressBytes().CopyTo(ip, 16);
        udp.CopyTo(ip, 20);
        uint sum = 0;
        for (var i = 0; i + 1 < 20; i += 2) sum += (uint)((ip[i] << 8) | ip[i + 1]);
        while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        var checksum = (ushort)~sum;
        ip[10] = (byte)(checksum >> 8); ip[11] = (byte)checksum;
        var frame = new byte[14 + ip.Length];
        frame[0] = 0x02; frame[5] = 0x02;
        frame[6] = 0x02; frame[11] = 0x01;
        frame[12] = 0x08; frame[13] = 0x00;
        ip.CopyTo(frame, 14);
        return frame;
    }
}
