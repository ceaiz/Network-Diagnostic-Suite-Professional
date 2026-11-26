using System.Diagnostics;
using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.0 Phase 0.4: capture-to-display latency instrumentation and the
/// repeatable synthetic workload used for the before/after measurement.
/// The workload pushes a known stream of synthetic decoded packets through
/// PacketRingBuffer + TrafficAggregator exactly the way
/// LiveCaptureService.HandleFrame does (Buffer.Add + Aggregator.Observe),
/// then consumes snapshots the way TrafficInspectorViewModel does (buffer
/// snapshot of 2000 + the four aggregator reads) and records the resulting
/// latency distribution in a PipelineLatencyTracker. WPF dispatch and
/// presentation are NOT part of this measurement — they cannot run in the
/// sandbox and are measured on Windows CI by GuiPerformanceTests.
/// </summary>
public sealed class LatencyStatsTests
{
    [Fact]
    public void FromMilliseconds_ComputesDistribution()
    {
        var samples = Enumerable.Range(1, 100).Select(i => (double)i).ToList();
        var stats = LatencyStats.FromMilliseconds(samples);
        Assert.Equal(100, stats.Count);
        Assert.Equal(50.5, stats.AverageMs);
        Assert.Equal(50.5, stats.MedianMs);
        Assert.Equal(95, stats.P95Ms);
        Assert.Equal(100, stats.MaxMs);
    }

    [Fact]
    public void FromMilliseconds_EmptyAndSingle()
    {
        var empty = LatencyStats.FromMilliseconds([]);
        Assert.Equal(0, empty.Count);
        Assert.Equal(0, empty.MaxMs);
        var single = LatencyStats.FromMilliseconds([42.0]);
        Assert.Equal(1, single.Count);
        Assert.Equal(42, single.MedianMs);
        Assert.Equal(42, single.P95Ms);
        Assert.Equal(42, single.MaxMs);
    }

    [Fact]
    public void Tracker_IgnoresUnstampedAndClampsNegative()
    {
        var tracker = new PipelineLatencyTracker();
        tracker.Record(0, Stopwatch.GetTimestamp());
        Assert.Equal(0, tracker.TotalRecorded);
        var now = Stopwatch.GetTimestamp();
        tracker.Record(now + Stopwatch.Frequency, now); // consume "before" capture → clamped to 0
        var stats = tracker.Snapshot();
        Assert.Equal(1, stats.Count);
        Assert.Equal(0, stats.MaxMs);
    }

    [Fact]
    public void Tracker_WindowEvictsOldest()
    {
        var tracker = new PipelineLatencyTracker();
        var baseTicks = Stopwatch.GetTimestamp();
        var oneSecond = Stopwatch.Frequency;
        for (var i = 0; i < PipelineLatencyTracker.WindowCapacity + 100; i++)
        {
            // Latency grows with i (0 ms .. ~5 s); the window must keep the newest.
            tracker.Record(baseTicks, baseTicks + i * oneSecond / 1000);
        }
        var stats = tracker.Snapshot();
        Assert.Equal(PipelineLatencyTracker.WindowCapacity, stats.Count);
        Assert.Equal(PipelineLatencyTracker.WindowCapacity + 100, tracker.TotalRecorded);
        Assert.True(stats.MedianMs > 1000, $"median {stats.MedianMs} ms should reflect the newest window, not the evicted head");
    }
}

public sealed class InspectorLatencyWorkloadTests
{
    private static DecodedPacket SyntheticPacket(int i, long captureTicks)
    {
        var source = IPAddress.Parse($"192.168.1.{10 + i % 40}");
        var destination = IPAddress.Parse($"93.184.216.{1 + i % 50}");
        var protocol = (i % 10) switch
        {
            0 => TrafficProtocol.Dns,
            1 => TrafficProtocol.Http,
            2 => TrafficProtocol.Udp,
            3 => TrafficProtocol.Tcp,
            _ => TrafficProtocol.Https,
        };
        return new DecodedPacket(
            DateTimeOffset.UtcNow, source.ToString(), destination.ToString(),
            40000 + i % 2000, protocol == TrafficProtocol.Dns ? 53 : 443, protocol,
            200 + i % 1200, true, [], source, destination,
            MonotonicCaptureTicks: captureTicks);
    }

    /// <summary>
    /// The Phase 0.4 baseline/after workload: 50 rounds × 100 packets
    /// stamped at push time (a defined 5,000-packet stream), each round
    /// consumed VM-style. Records the newest packet's capture-to-consume
    /// latency per round — the in-process pipeline latency. This number is
    /// expected to be milliseconds at most; the user-visible delay lives in
    /// the WPF timer cadence/priority, which this test cannot exercise.
    /// </summary>
    [Fact]
    public void SyntheticWorkload_StreamingConsume_LatencyIsInProcessScale()
    {
        var buffer = new PacketRingBuffer(10_000);
        var aggregator = new TrafficAggregator();
        var tracker = new PipelineLatencyTracker();
        DecodedPacket? lastRecorded = null;

        for (var round = 0; round < 50; round++)
        {
            for (var i = 0; i < 100; i++)
            {
                var index = round * 100 + i;
                var packet = SyntheticPacket(index, Stopwatch.GetTimestamp());
                buffer.Add(packet);
                aggregator.Observe(packet, index % 7 == 0 ? null : "synthetic-app");
            }

            // Consume the way the VM does on its ticks.
            var snapshot = buffer.Snapshot(2000);
            _ = aggregator.ThroughputSeries(60);
            _ = aggregator.ProcessTraffic();
            _ = aggregator.ProtocolShare();
            _ = aggregator.TopDestinations(10);
            Assert.NotEmpty(snapshot);
            if (!ReferenceEquals(snapshot[0], lastRecorded))
            {
                lastRecorded = snapshot[0];
                tracker.RecordPacket(snapshot[0], Stopwatch.GetTimestamp());
            }
        }

        var stats = tracker.Snapshot();
        Assert.Equal(50, stats.Count);
        Assert.Equal(5_000, buffer.Count);
        Assert.Equal(0, buffer.DroppedCount);
        // Generous sandbox bound (same scale as the GuiPerformanceTests
        // TICK budget): the in-process pipeline must be nowhere near the
        // seconds-scale delay reported for the live display.
        Assert.True(stats.P95Ms < 100, $"in-process p95 latency {stats.P95Ms:F2} ms exceeds 100 ms");
        Assert.True(stats.MaxMs < 1000, $"in-process max latency {stats.MaxMs:F2} ms exceeds 1000 ms");
    }

    /// <summary>
    /// Data-age semantics: a stream captured over a simulated 5 s window
    /// ending 1 s ago, consumed in one snapshot. The consumed snapshot's
    /// latency distribution must reflect the packets' ages (newest ≈ 1 s,
    /// the 2,000-packet window's oldest ≈ 3 s at 1 packet/ms), proving the
    /// tracker measures capture→consume age and not processing time alone.
    /// </summary>
    [Fact]
    public void SyntheticWorkload_BackdatedStream_SnapshotAgesMatchCaptureSpread()
    {
        var buffer = new PacketRingBuffer(10_000);
        var aggregator = new TrafficAggregator();
        var tracker = new PipelineLatencyTracker();
        var ticksPerPacket = Stopwatch.Frequency / 1000; // 1 packet per ms
        var windowStart = Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency;

        for (var i = 0; i < 5_000; i++)
        {
            var packet = SyntheticPacket(i, windowStart + i * ticksPerPacket);
            buffer.Add(packet);
            aggregator.Observe(packet, "synthetic-app");
        }

        var snapshot = buffer.Snapshot(2000);
        var recorded = tracker.RecordSnapshot(snapshot, Stopwatch.GetTimestamp());
        Assert.Equal(2000, recorded);

        var stats = tracker.Snapshot();
        Assert.Equal(2000, stats.Count);
        // Newest packet was captured ~1 s ago; oldest in window ~3 s ago.
        // Tolerances absorb the test's own execution time.
        Assert.InRange(stats.MedianMs, 1000, 3000);
        Assert.InRange(stats.MaxMs, 2500, 4500);
        Assert.True(stats.P95Ms >= stats.MedianMs);
    }
}
