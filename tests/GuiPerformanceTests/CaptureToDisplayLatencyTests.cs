using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using NetworkDiagnostic.Network;
using Xunit;
using Xunit.Abstractions;

namespace GuiPerformanceTests;

/// <summary>
/// v2.7.0 Phase 0.4 / Phase 4 artifact: capture-to-display latency lines
/// for gui-performance.txt, in the same style as the existing INGEST /
/// TICK / CHART RENDER lines. A synthetic stream is pushed through the
/// REAL pipeline components (LiveCaptureService's PacketRingBuffer +
/// TrafficAggregator, attributed against a synthetic owner-table snapshot
/// exactly the way LiveCaptureService.HandleFrame does it), stamped with
/// the monotonic capture clock the capture service stamps live frames
/// with, and consumed the way TrafficInspectorViewModel consumes (buffer
/// snapshot of 2000 + the four aggregator reads per tick). The measured
/// latency is the in-process pipeline segment — capture stamp to snapshot
/// consumption. WPF dispatch/presentation time is covered separately by
/// the TICK and CHART RENDER lines; this test adds the missing
/// capture-to-consume segment so the artifact carries the whole chain.
/// Like the other GuiPerformanceTests, this runs on Windows CI only
/// (net10.0-windows); the identical workload runs in the sandbox as
/// UnitTests' InspectorLatencyWorkloadTests.
/// </summary>
public sealed class CaptureToDisplayLatencyTests
{
    private readonly ITestOutputHelper _output;

    public CaptureToDisplayLatencyTests(ITestOutputHelper output) => _output = output;

    private static readonly string PerfFilePath =
        Path.Combine(AppContext.BaseDirectory, "gui-performance.txt");

    private void RecordPerfLine(string line)
    {
        _output.WriteLine(line);
        File.AppendAllText(PerfFilePath,
            line + Environment.NewLine, Encoding.UTF8);
    }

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
            _ => TrafficProtocol.Https
        };
        return new DecodedPacket(
            DateTimeOffset.UtcNow, source.ToString(), destination.ToString(),
            40000 + i % 2000, protocol == TrafficProtocol.Dns ? 53 : 443, protocol,
            200 + i % 1200, true, [], source, destination,
            MonotonicCaptureTicks: captureTicks);
    }

    private static string Format(string label, LatencyStats stats) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"CAPTURE-TO-DISPLAY ({label}): median {stats.MedianMs:F2} ms, avg {stats.AverageMs:F2} ms, p95 {stats.P95Ms:F2} ms, max {stats.MaxMs:F2} ms over {stats.Count} samples");

    [Fact]
    public void CaptureToDisplayLatency_SyntheticWorkload_ThroughRealPipeline()
    {
        using var capture = new LiveCaptureService();

        // Synthetic owner table so attribution runs on the ingest path,
        // as it does for live frames in LiveCaptureService.HandleFrame.
        var rows = new List<ConnectionRow>();
        for (var r = 0; r < 200; r++)
        {
            rows.Add(new ConnectionRow(r % 3 != 0,
                IPAddress.Parse($"192.168.1.{10 + r % 40}"), 40000 + r,
                IPAddress.Parse("93.184.216.1"), 443, 1000 + r));
        }
        var table = new ConnectionTableSnapshot(rows);

        // Streaming segment: 50 rounds x 100 packets stamped at push time,
        // consumed VM-style after each round; the newest packet's latency
        // is recorded per consume (the VM's own recording pattern).
        DecodedPacket? lastRecorded = null;
        for (var round = 0; round < 50; round++)
        {
            for (var i = 0; i < 100; i++)
            {
                var index = round * 100 + i;
                var packet = SyntheticPacket(index, Stopwatch.GetTimestamp());
                var pid = ProcessAttributionMatcher.Match(packet, table);
                capture.Buffer.Add(packet);
                capture.Aggregator.Observe(packet, pid is null ? null : "synthetic-app");
            }
            var snapshot = capture.Buffer.Snapshot(2000);
            _ = capture.Aggregator.ThroughputSeries(60);
            _ = capture.Aggregator.ProcessTraffic();
            _ = capture.Aggregator.ProtocolShare();
            _ = capture.Aggregator.TopDestinations(10);
            Assert.NotEmpty(snapshot);
            if (!ReferenceEquals(snapshot[0], lastRecorded))
            {
                lastRecorded = snapshot[0];
                capture.Latency.RecordPacket(snapshot[0], Stopwatch.GetTimestamp());
            }
        }
        var streaming = capture.Latency.Snapshot();
        Assert.Equal(50, streaming.Count);
        RecordPerfLine(Format("synthetic pipeline, newest packet per 500 ms consume", streaming));
        Assert.True(streaming.P95Ms < 100, $"Capture-to-display p95 too slow: {streaming.P95Ms:F2} ms");

        // Full-window segment: every packet of one consumed snapshot.
        capture.Latency.Clear();
        var window = capture.Buffer.Snapshot(2000);
        var recorded = capture.Latency.RecordSnapshot(window, Stopwatch.GetTimestamp());
        var fullWindow = capture.Latency.Snapshot();
        Assert.Equal(window.Count, recorded);
        RecordPerfLine(Format("synthetic pipeline, full 2000-packet snapshot window", fullWindow));
        Assert.True(fullWindow.P95Ms < 100, $"Capture-to-display full-window p95 too slow: {fullWindow.P95Ms:F2} ms");
    }
}
