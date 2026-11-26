using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.1 end-to-end Traffic tests (hotfix Phase 1, item 5): synthetic
/// frames go through the REAL pipeline entry point the capture loops use
/// (LiveCaptureService.IngestFrame → decode → attribution → ring buffer →
/// aggregator) and the far end must be NON-EMPTY with the data intact.
/// Before the hotfix no test exercised this path — the latency tests fed
/// the buffer/aggregator directly — which is part of how the v2.7.0
/// "Inspector completely dead" regression shipped behind a green CI.
/// Also covered: malformed/adversarial frames must never throw out of
/// the ingest path (a throw is what silently killed the capture loop).
/// </summary>
public sealed class LiveCaptureIngestTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    // ── frame builders (Ethernet / IPv4 / UDP / TCP, checksummed) ──────

    private static byte[] Ethernet(byte[] payload, ushort etherType)
    {
        var frame = new byte[14 + payload.Length];
        frame[0] = 0x02; frame[1] = 0x00; frame[2] = 0x00; frame[3] = 0x00; frame[4] = 0x00; frame[5] = 0x02; // dst MAC
        frame[6] = 0x02; frame[7] = 0x00; frame[8] = 0x00; frame[9] = 0x00; frame[10] = 0x00; frame[11] = 0x01; // src MAC
        frame[12] = (byte)(etherType >> 8); frame[13] = (byte)etherType;
        payload.CopyTo(frame, 14);
        return frame;
    }

    private static byte[] Ipv4(byte protocol, byte[] payload, string src, string dst)
    {
        var packet = new byte[20 + payload.Length];
        packet[0] = 0x45;
        packet[2] = (byte)(packet.Length >> 8); packet[3] = (byte)packet.Length;
        packet[5] = 0x01; // id low byte
        packet[8] = 64;   // TTL
        packet[9] = protocol;
        IPAddress.Parse(src).GetAddressBytes().CopyTo(packet, 12);
        IPAddress.Parse(dst).GetAddressBytes().CopyTo(packet, 16);
        payload.CopyTo(packet, 20);
        var checksum = HeaderChecksum(packet.AsSpan(0, 20));
        packet[10] = (byte)(checksum >> 8); packet[11] = (byte)checksum;
        return packet;
    }

    private static ushort HeaderChecksum(ReadOnlySpan<byte> header)
    {
        uint sum = 0;
        for (var i = 0; i + 1 < header.Length; i += 2)
            sum += (uint)((header[i] << 8) | header[i + 1]);
        while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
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

    private static byte[] Tcp(ushort srcPort, ushort dstPort)
    {
        var segment = new byte[20];
        segment[0] = (byte)(srcPort >> 8); segment[1] = (byte)srcPort;
        segment[2] = (byte)(dstPort >> 8); segment[3] = (byte)dstPort;
        segment[12] = 0x50; // data offset 20 bytes
        segment[13] = 0x18; // PSH+ACK
        segment[14] = 0x40; segment[15] = 0x00; // window
        return segment;
    }

    private static byte[] UdpFrame(string src, string dst, ushort sport = 51000, ushort dport = 53) =>
        Ethernet(Ipv4(17, Udp(sport, dport, [1, 2, 3, 4]), src, dst), 0x0800);

    private static byte[] TcpFrame(string src, string dst, ushort sport = 51001, ushort dport = 443) =>
        Ethernet(Ipv4(6, Tcp(sport, dport), src, dst), 0x0800);

    // ── the end-to-end assertions ───────────────────────────────────────

    [Fact]
    public void SyntheticFrames_ThroughRealIngest_ListEndsUpNonEmpty_WithData()
    {
        using var capture = new LiveCaptureService();
        for (var i = 0; i < 10; i++)
            capture.IngestFrame(UdpFrame("192.168.1.10", "1.1.1.1"), LinkFrameKind.Ethernet, Ts);
        for (var i = 0; i < 5; i++)
            capture.IngestFrame(TcpFrame("192.168.1.10", "93.184.216.34"), LinkFrameKind.Ethernet, Ts);

        // The Inspector's list model reads this snapshot: it must be non-empty.
        var snapshot = capture.Buffer.Snapshot(2000);
        Assert.Equal(15, snapshot.Count);
        Assert.Contains(snapshot, p => p.DestinationAddress == "1.1.1.1" && p.DestinationPort == 53);
        Assert.Contains(snapshot, p => p.DestinationAddress == "93.184.216.34" && p.DestinationPort == 443);

        // The chart snapshot (aggregator) must carry the same traffic.
        Assert.NotEmpty(capture.Aggregator.ProtocolShare());
        Assert.NotEmpty(capture.Aggregator.TopDestinations(10));
        Assert.NotEmpty(capture.Aggregator.ThroughputSeries(60));
        // Attribution ran on the real path and dropped nothing: the
        // per-process aggregation has a bucket for the ingested traffic
        // (a real process name on Windows, "Unavailable" where owner
        // tables cannot be read — both are honest classifications).
        Assert.NotEmpty(capture.Aggregator.ProcessTraffic());
    }

    [Fact]
    public void RawIpFrames_ThroughRealIngest_AreCaptured()
    {
        using var capture = new LiveCaptureService();
        var rawIp = Ipv4(17, Udp(51000, 53, [9, 9]), "192.168.1.10", "8.8.8.8");
        capture.IngestFrame(rawIp, LinkFrameKind.RawIp, Ts);
        var snapshot = capture.Buffer.Snapshot(10);
        Assert.Single(snapshot);
        Assert.Equal("8.8.8.8", snapshot[0].DestinationAddress);
    }

    [Fact]
    public void MalformedAndTruncatedFrames_NeverThrow_AndPipelineStaysHealthy()
    {
        using var capture = new LiveCaptureService();
        var junk = new byte[][] { [], [0x00], [0xFF, 0xEE, 0xDD], new byte[13], new byte[14] };
        foreach (var frame in junk)
        {
            // The assertion is the absence of an exception: a throw here is
            // what used to fault the capture loop task silently. (Some
            // junk legitimately decodes to an "Other" row — the decoder is
            // deliberately lenient — so no packet-count claim is made.)
            capture.IngestFrame(frame, LinkFrameKind.Ethernet, Ts);
            capture.IngestFrame(frame, LinkFrameKind.RawIp, Ts);
        }
        var before = capture.Buffer.Count;
        capture.IngestFrame(UdpFrame("192.168.1.10", "1.1.1.1"), LinkFrameKind.Ethernet, Ts);
        Assert.Equal(before + 1, capture.Buffer.Count);
    }

    [Fact]
    public void NonIpEtherType_ThroughRealIngest_DoesNotThrow()
    {
        using var capture = new LiveCaptureService();
        // LLDP (0x88CC) and ARP (0x0806): decode to non-IP rows or nothing,
        // but the ingest path — attribution included — must not throw.
        capture.IngestFrame(Ethernet([1, 2, 3, 4, 5, 6, 7, 8], 0x88CC), LinkFrameKind.Ethernet, Ts);
        capture.IngestFrame(Ethernet(new byte[28], 0x0806), LinkFrameKind.Ethernet, Ts);
    }
}
