using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.0 Phase 0.4: chart freshness regression tests. The failure mode
/// they guard against: an asynchronously-completing older refresh
/// overwriting a newer snapshot, so charts show stale values while fresh
/// data was already available. The aggregator reads are synchronous and
/// uncached — every read reflects every packet observed so far — and the
/// SnapshotSequenceGate the view model publishes through rejects any
/// out-of-order completion. If either property regresses (a cached
/// snapshot is introduced, or the gate is bypassed), these tests fail.
/// </summary>
public sealed class InspectorFreshnessTests
{
    private static readonly DateTimeOffset Base = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static DecodedPacket Packet(int length, TrafficProtocol protocol = TrafficProtocol.Https) => new(
        Base, "192.168.1.10", "8.8.8.8", 51000, 443, protocol, length, true, [],
        IPAddress.Parse("192.168.1.10"), IPAddress.Parse("8.8.8.8"));

    [Fact]
    public void Aggregator_EveryReadReflectsAllPacketsObservedSoFar()
    {
        var agg = new TrafficAggregator(() => Base);
        agg.Observe(Packet(100), "app");
        var first = agg.ProcessTraffic();
        Assert.Equal(100, first[0].TotalBytes);

        // New traffic arrives; the very next read — within the same refresh
        // cycle — must already include it. A cached snapshot would fail here.
        agg.Observe(Packet(250), "app");
        agg.Observe(Packet(50, TrafficProtocol.Dns), "app");
        var second = agg.ProcessTraffic();
        Assert.Equal(400, second[0].TotalBytes);
        Assert.Equal(3, second[0].Packets);
        Assert.Equal(400, agg.ProtocolShare().Sum(r => r.Bytes));
        Assert.Equal(400, agg.TopDestinations(10)[0].Bytes);
    }

    [Fact]
    public void Gate_OlderSequenceCannotOverwriteNewer()
    {
        var gate = new SnapshotSequenceGate();
        var older = gate.Next();
        var newer = gate.Next();
        Assert.True(gate.TryApply(newer));
        Assert.False(gate.TryApply(older), "stale snapshot was allowed to overwrite a newer one");
        Assert.False(gate.TryApply(newer), "the same snapshot must not apply twice");
        var next = gate.Next();
        Assert.True(gate.TryApply(next));
        Assert.Equal(next, gate.LastApplied);
    }

    /// <summary>
    /// The view-model publish pattern, replicated end to end: tick 1 takes
    /// a snapshot and starts slow async work; more traffic arrives; tick 2
    /// takes a fresher snapshot and publishes; tick 1's async work finally
    /// completes and tries to publish its stale snapshot — the published
    /// values must remain tick 2's.
    /// </summary>
    [Fact]
    public void SimulatedChartTicks_StaleAsyncCompletion_IsDropped()
    {
        var agg = new TrafficAggregator(() => Base);
        var gate = new SnapshotSequenceGate();
        IReadOnlyList<ProcessTrafficRow>? published = null;

        // Tick 1: snapshot taken, async enrichment starts (result pending).
        agg.Observe(Packet(100), "app");
        var tick1Sequence = gate.Next();
        var tick1Snapshot = agg.ProcessTraffic();

        // More traffic; tick 2 runs to completion and publishes.
        agg.Observe(Packet(900), "app");
        var tick2Sequence = gate.Next();
        var tick2Snapshot = agg.ProcessTraffic();
        Assert.True(gate.TryApply(tick2Sequence));
        published = tick2Snapshot;

        // Tick 1's async work completes late: its publish must be rejected.
        Assert.False(gate.TryApply(tick1Sequence));
        Assert.NotNull(published);
        Assert.Equal(1000, published[0].TotalBytes);
        Assert.Equal(100, tick1Snapshot[0].TotalBytes); // proves tick 1 really was stale
    }

    [Fact]
    public void BufferSnapshot_ReflectsNewPacketsImmediately()
    {
        var buffer = new PacketRingBuffer(100);
        buffer.Add(Packet(100));
        Assert.Single(buffer.Snapshot(10));
        buffer.Add(Packet(200));
        var snapshot = buffer.Snapshot(10);
        Assert.Equal(2, snapshot.Count);
        Assert.Equal(200, snapshot[0].Length); // newest first, already visible
    }
}
