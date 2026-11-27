using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace NetworkDiagnostic.UnitTests;

/// <summary>
/// v2.9.1 (Item 1): the Live Traffic stall instrumentation + true
/// session rebuild. In 2.9.0 the only production signal was the ring
/// buffer count and a watchdog "restart" was stop+start on the same
/// instances — the owner's stall froze at ~443 items across every
/// restart. These tests pin the stage counters (every stage accounted,
/// lifetime-monotonic) and the rebuild contract (fresh state, counters
/// keep advancing, rebuild not hostage to a blocked ingest caller).
/// The 30-minute-equivalent soak lives in DefectArchiveTests.
/// </summary>
public sealed class LiveTrafficPipelineTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

    // ── frame builders (Ethernet / IPv4 / UDP / TCP / ARP) ────────────

    private static byte[] Ethernet(byte[] payload, ushort etherType, bool broadcast = false)
    {
        var frame = new byte[14 + payload.Length];
        if (broadcast)
        {
            for (var i = 0; i < 6; i++) frame[i] = 0xFF;
        }
        else
        {
            frame[0] = 0x02; frame[5] = 0x02;
        }
        frame[6] = 0x02; frame[11] = 0x01;
        frame[12] = (byte)(etherType >> 8); frame[13] = (byte)etherType;
        payload.CopyTo(frame, 14);
        return frame;
    }

    private static byte[] Ipv4(byte protocol, byte[] payload, string src, string dst)
    {
        var packet = new byte[20 + payload.Length];
        packet[0] = 0x45;
        packet[2] = (byte)(packet.Length >> 8); packet[3] = (byte)packet.Length;
        packet[5] = 0x01;
        packet[8] = 64;
        packet[9] = protocol;
        IPAddress.Parse(src).GetAddressBytes().CopyTo(packet, 12);
        IPAddress.Parse(dst).GetAddressBytes().CopyTo(packet, 16);
        payload.CopyTo(packet, 20);
        uint sum = 0;
        for (var i = 0; i + 1 < 20; i += 2) sum += (uint)((packet[i] << 8) | packet[i + 1]);
        while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        var checksum = (ushort)~sum;
        packet[10] = (byte)(checksum >> 8); packet[11] = (byte)checksum;
        return packet;
    }

    private static byte[] Udp(ushort srcPort, ushort dstPort, byte[] payload)
    {
        var segment = new byte[8 + payload.Length];
        segment[0] = (byte)(srcPort >> 8); segment[1] = (byte)srcPort;
        segment[2] = (byte)(dstPort >> 8); segment[3] = (byte)dstPort;
        segment[4] = (byte)(segment.Length >> 8); segment[5] = (byte)segment.Length;
        payload.CopyTo(segment, 8);
        return segment;
    }

    private static byte[] Tcp(ushort srcPort, ushort dstPort, byte[] payload)
    {
        var segment = new byte[20 + payload.Length];
        segment[0] = (byte)(srcPort >> 8); segment[1] = (byte)srcPort;
        segment[2] = (byte)(dstPort >> 8); segment[3] = (byte)dstPort;
        segment[12] = 0x50;
        segment[13] = 0x18;
        segment[14] = 0x40;
        payload.CopyTo(segment, 20);
        return segment;
    }

    internal static byte[] HttpsBulkFrame(string src, string dst, ushort sport, int payloadBytes = 1200) =>
        Ethernet(Ipv4(6, Tcp(sport, 443, new byte[payloadBytes]), src, dst), 0x0800);

    internal static byte[] DnsFrame(string src, string dst, ushort sport) =>
        Ethernet(Ipv4(17, Udp(sport, 53, [0x12, 0x34, 0x01, 0x00]), src, dst), 0x0800);

    internal static byte[] BroadcastUdpFrame(string src, ushort sport) =>
        Ethernet(Ipv4(17, Udp(sport, 1900, [0x4D]), src, "255.255.255.255"), 0x0800, broadcast: true);

    internal static byte[] ArpFrame(string senderIp, string targetIp)
    {
        var arp = new byte[28];
        arp[1] = 0x01;                       // hardware type: Ethernet
        arp[2] = 0x08;                       // protocol type: IPv4
        arp[4] = 6; arp[5] = 4;              // hw/proto sizes
        arp[7] = 0x01;                       // operation: request
        arp[8] = 0x02; arp[13] = 0x01;       // sender MAC
        IPAddress.Parse(senderIp).GetAddressBytes().CopyTo(arp, 14);
        IPAddress.Parse(targetIp).GetAddressBytes().CopyTo(arp, 24);
        return Ethernet(arp, 0x0806, broadcast: true);
    }

    // ── stage counters ─────────────────────────────────────────────────

    [Fact]
    public void StageCounters_AccountForEveryStage_OnAMixedIngest()
    {
        using var capture = new LiveCaptureService();
        const int https = 12, dns = 4, arp = 2, broadcast = 2;
        for (var i = 0; i < https; i++)
            capture.IngestFrame(HttpsBulkFrame("192.168.1.10", "142.250.1.1", (ushort)(50000 + i)), LinkFrameKind.Ethernet, Ts);
        for (var i = 0; i < dns; i++)
            capture.IngestFrame(DnsFrame("192.168.1.10", "1.1.1.1", (ushort)(51000 + i)), LinkFrameKind.Ethernet, Ts);
        for (var i = 0; i < arp; i++)
            capture.IngestFrame(ArpFrame("192.168.1.1", "192.168.1.10"), LinkFrameKind.Ethernet, Ts);
        for (var i = 0; i < broadcast; i++)
            capture.IngestFrame(BroadcastUdpFrame("192.168.1.20", (ushort)(52000 + i)), LinkFrameKind.Ethernet, Ts);
        // One undecodable frame (EtherType the decoder cannot place):
        capture.IngestFrame([0x02, 0x00, 0x00, 0x00, 0x00, 0x02, 0x02, 0x00, 0x00, 0x00, 0x00, 0x01, 0x12, 0x34, 0x00],
            LinkFrameKind.Ethernet, Ts);

        var counters = capture.StageCounters;
        var fed = https + dns + arp + broadcast + 1;
        Assert.Equal(fed, counters.Captured);
        // Nothing vanishes between stages: every captured frame is
        // either decoded or counted as decode-dropped, and every
        // decoded packet is attributed, enqueued and aggregated.
        Assert.Equal(counters.Captured, counters.Decoded + counters.DecodeDropped);
        Assert.Equal(counters.Decoded, counters.Attributed);
        Assert.Equal(counters.Decoded, counters.Enqueued);
        Assert.Equal(counters.Decoded, counters.Aggregated);
        Assert.True(counters.Decoded >= https + dns + arp + broadcast);

        var snapshot = capture.GetStageSnapshot();
        Assert.Equal(counters.Enqueued, snapshot.Enqueued);
        Assert.Equal(capture.Buffer.Count, snapshot.BufferDepth);
        var line = snapshot.Format();
        foreach (var stage in new[] { "device=", "captured=", "decoded=", "attributed=", "enqueued=", "aggregated=", "bufferDepth=" })
            Assert.Contains(stage, line);
    }

    // ── the true rebuild ───────────────────────────────────────────────

    [Fact]
    public async Task SessionRebuild_SwapsEveryPipelineInstance_AndLifetimeCountersKeepAdvancing()
    {
        using var capture = new LiveCaptureService();
        for (var i = 0; i < 100; i++)
            capture.IngestFrame(DnsFrame("192.168.1.10", "1.1.1.1", (ushort)(51000 + i)), LinkFrameKind.Ethernet, Ts);
        var oldBuffer = capture.Buffer;
        var oldAggregator = capture.Aggregator;
        var oldGuard = capture.IngestGuard;
        var oldAttribution = capture.Attribution;
        Assert.Equal(0, capture.SessionGeneration);
        Assert.Equal(100, capture.StageCounters.Enqueued);

        await capture.RestartSessionAsync("127.0.0.1");

        // The rebuild contract: NOTHING the stall could live in survives.
        Assert.Equal(1, capture.SessionGeneration);
        Assert.NotSame(oldBuffer, capture.Buffer);
        Assert.NotSame(oldAggregator, capture.Aggregator);
        Assert.NotSame(oldGuard, capture.IngestGuard);
        Assert.NotSame(oldAttribution, capture.Attribution);
        Assert.Equal(0, capture.Buffer.Count);
        // Lifetime counters are NOT reset by the rebuild — that
        // monotonicity is what keeps the watchdog's progress signal
        // meaningful across restarts.
        Assert.Equal(100, capture.StageCounters.Enqueued);

        for (var i = 0; i < 50; i++)
            capture.IngestFrame(DnsFrame("192.168.1.10", "1.1.1.1", (ushort)(52000 + i)), LinkFrameKind.Ethernet, Ts);
        Assert.Equal(150, capture.StageCounters.Enqueued);
        Assert.Equal(50, capture.Buffer.Count); // new traffic lands in the NEW buffer
    }

    [Fact]
    public async Task SessionRebuild_CompletesWhileAnIngestCallerIsBlockedMidRun_ThenConsumptionResumes()
    {
        // The mid-run wedge analogue: a caller feeding the pipeline
        // blocks halfway through a run. The rebuild (bounded stop +
        // state swap) must still complete — the 2.9.0 stop awaited the
        // capture task with no timeout, so a wedged loop wedged the
        // restart too — and once the caller resumes, its frames must
        // land in the NEW session state with the lifetime counter
        // advancing past the pre-stall total.
        using var capture = new LiveCaptureService();
        var gate = new ManualResetEventSlim(false);
        var blocked = new ManualResetEventSlim(false);
        var feeder = Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                capture.IngestFrame(DnsFrame("192.168.1.10", "1.1.1.1", (ushort)(51000 + (i % 500))), LinkFrameKind.Ethernet, Ts);
                if (i == 99)
                {
                    blocked.Set();
                    gate.Wait();
                }
            }
        });
        Assert.True(blocked.Wait(TimeSpan.FromSeconds(10)), "feeder never reached the block point");
        Assert.Equal(100, capture.StageCounters.Enqueued);

        await capture.RestartSessionAsync("127.0.0.1").WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, capture.SessionGeneration);

        gate.Set();
        await feeder.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(200, capture.StageCounters.Enqueued);
        Assert.Equal(100, capture.Buffer.Count); // the post-rebuild 100 are in the new buffer
    }
}
