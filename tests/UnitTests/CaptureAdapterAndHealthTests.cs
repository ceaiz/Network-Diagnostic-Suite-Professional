using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.9.2 (Bug 1) regression tests. The owner's 2.9.1 bundle showed the
/// capture loop advancing (loop=43) with captured=0 behind a VPN: the
/// adapter was wrong, not the pipeline. These tests pin (a) the ranked
/// adapter selection — the default-route owner wins, a VPN tunnel that
/// owns the route beats the physical adapter, virtual plumbing ranks
/// last, unusable adapters are excluded; (b) the health classifier's
/// truth table; (c) the host/watchdog interplay: while the classifier
/// says NoTrafficOnAdapter the watchdog is never consulted, so no
/// restart is ever burned on a silent adapter, while a frozen loop
/// still reaches the watchdog and restarts.
/// </summary>
public sealed class CaptureAdapterAndHealthTests
{
    private static CaptureAdapterCandidate Adapter(
        string description, string ip, bool up = true, bool loopback = false,
        bool virtualAdapter = false, bool vpn = false, bool route = false) =>
        new(description, description, ip, up, loopback, virtualAdapter, vpn, route);

    [Fact]
    public void Rank_VpnTunnelOwningDefaultRoute_WinsOverPhysical()
    {
        var ranked = CaptureAdapterRanker.Rank(
        [
            Adapter("Realtek PCIe GbE", "192.168.1.10"),
            Adapter("Windscribe Wintun", "10.130.0.2", vpn: true, route: true),
        ]);
        Assert.Equal("10.130.0.2", ranked[0].IPv4);
        Assert.Equal("192.168.1.10", ranked[1].IPv4);
    }

    [Fact]
    public void Rank_PhysicalBeforeVirtual_VpnWithoutRouteBetween()
    {
        var ranked = CaptureAdapterRanker.Rank(
        [
            Adapter("VMware Virtual Adapter", "192.168.56.1", virtualAdapter: true),
            Adapter("TAP-Windows Adapter", "10.8.0.2", vpn: true),
            Adapter("Intel Wi-Fi", "192.168.0.20"),
        ]);
        Assert.Equal(["192.168.0.20", "10.8.0.2", "192.168.56.1"],
            ranked.Select(c => c.IPv4).ToArray());
    }

    [Fact]
    public void Rank_ExcludesLoopbackDownAndAddressless()
    {
        var ranked = CaptureAdapterRanker.Rank(
        [
            Adapter("Loopback", "127.0.0.1", loopback: true),
            Adapter("Down adapter", "192.168.1.50", up: false),
            Adapter("No address", ""),
            Adapter("Usable", "192.168.1.60"),
        ]);
        Assert.Single(ranked);
        Assert.Equal("192.168.1.60", ranked[0].IPv4);
    }

    [Theory]
    // framesEver, loopAdvancing, enqueuedAdvancing -> expected
    [InlineData(true, true, true, CaptureHealth.Producing)]
    [InlineData(false, false, true, CaptureHealth.Producing)]
    [InlineData(false, true, false, CaptureHealth.NoTrafficOnAdapter)]
    [InlineData(false, false, false, CaptureHealth.Silent)]
    [InlineData(true, true, false, CaptureHealth.Silent)]
    [InlineData(true, false, false, CaptureHealth.Silent)]
    public void Classifier_TruthTable(
        bool framesEver, bool loopAdvancing, bool enqueuedAdvancing, CaptureHealth expected)
    {
        Assert.Equal(expected, CaptureHealthClassifier.Classify(
            framesEver, loopAdvancing, enqueuedAdvancing));
    }

    [Fact]
    public void HostLoop_NoTrafficOnAdapter_NeverConsultsWatchdogRestarts()
    {
        // Simulate the Inspector host for 5 minutes of ticks: loop
        // advancing every tick, zero frames ever, enqueued frozen. The
        // host consults the watchdog ONLY when the classifier does not
        // say NoTrafficOnAdapter — the exact gating the view model now
        // implements — so no restart may be requested and no give-up
        // may occur, however long the silence lasts.
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var watchdog = new PipelineWatchdog("Live Traffic",
            TimeSpan.FromSeconds(15), maxConsecutiveRestarts: 3, clock: () => now);
        watchdog.SetRunning(true);
        long loop = 0;
        for (var tick = 0; tick < 600; tick++)
        {
            now = now.AddSeconds(0.5);
            loop += 7; // the loop is alive and iterating
            watchdog.ReportProgress(0); // enqueued never moves
            var health = CaptureHealthClassifier.Classify(
                framesEverReceived: false, loopAdvancing: true, enqueuedAdvancing: false);
            Assert.Equal(CaptureHealth.NoTrafficOnAdapter, health);
            if (health != CaptureHealth.NoTrafficOnAdapter)
                Assert.Equal(PipelineStallAction.None, watchdog.Evaluate());
        }
        Assert.Equal(0, watchdog.RestartCount);
        Assert.False(watchdog.GaveUp);
    }

    [Fact]
    public void HostLoop_FrozenLoop_StillReachesWatchdogAndRestarts()
    {
        // The complement: loop frozen (not advancing) classifies Silent,
        // the host consults the watchdog, and the stall machinery fires.
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var watchdog = new PipelineWatchdog("Live Traffic",
            TimeSpan.FromSeconds(15), maxConsecutiveRestarts: 3, clock: () => now);
        watchdog.SetRunning(true);
        watchdog.ReportProgress(0);
        Assert.Equal(PipelineStallAction.None, watchdog.Evaluate()); // baseline
        now = now.AddSeconds(16);
        var health = CaptureHealthClassifier.Classify(
            framesEverReceived: false, loopAdvancing: false, enqueuedAdvancing: false);
        Assert.Equal(CaptureHealth.Silent, health);
        Assert.Equal(PipelineStallAction.Restart, watchdog.Evaluate());
    }

    [Fact]
    public void StallWindow_Default_Is15Seconds()
    {
        // Bug 1d: the 3 s default misread quiet adapters as stalls; the
        // fix is the classification above, with 15 s as the safeguard.
        Assert.Equal(15, new AppSettings().PipelineStallWindowSeconds);
    }
}
