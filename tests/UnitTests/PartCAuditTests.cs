using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.9.0 (Part C): regression tests for the audit findings fixed in the
/// network layer. (Tracker/baseline/reassembly findings have their tests
/// beside their existing suites.)
/// </summary>
public sealed class PartCAuditTests
{
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    [Fact]
    public void Aggregator_DestinationMap_StaysCapped_OnLongCaptures()
    {
        // Finding 6: the per-destination map gained an entry for every
        // distinct remote address for the life of a capture. Feed more
        // distinct destinations than the cap and assert the map is
        // pruned — and the heaviest destination survives pruning.
        var aggregator = new TrafficAggregator();
        var now = DateTimeOffset.UtcNow;
        var total = TrafficAggregator.MaxDestinations + 500;
        for (var i = 0; i < total; i++)
        {
            var dst = $"10.{(i >> 16) & 0xFF}.{(i >> 8) & 0xFF}.{i & 0xFF}";
            aggregator.Observe(Decode(UdpPacket("192.168.1.10", dst), now), null);
        }
        // The heavy hitter: far more packets than any single feed above.
        for (var i = 0; i < 64; i++)
            aggregator.Observe(Decode(UdpPacket("192.168.1.10", "203.0.113.7"), now), null);

        var tops = aggregator.TopDestinations(int.MaxValue);
        Assert.True(tops.Count <= TrafficAggregator.MaxDestinations,
            $"destination map not capped: {tops.Count} entries");
        Assert.Equal("203.0.113.7", tops[0].DestinationAddress);
    }

    private static DecodedPacket Decode(byte[] ipPacket, DateTimeOffset ts)
    {
        var packet = PacketDecoder.Decode(ipPacket, LinkFrameKind.RawIp, ts, IsLocal);
        Assert.NotNull(packet);
        return packet;
    }

    private static byte[] UdpPacket(string src, string dst)
    {
        var segment = new byte[8 + 4];
        segment[0] = 0xC7; segment[1] = 0x38; // 51000
        segment[3] = 53;
        segment[4] = (byte)(segment.Length >> 8); segment[5] = (byte)segment.Length;
        var packet = new byte[20 + segment.Length];
        packet[0] = 0x45;
        packet[2] = (byte)(packet.Length >> 8); packet[3] = (byte)packet.Length;
        packet[5] = 0x01;
        packet[8] = 64;
        packet[9] = 17;
        IPAddress.Parse(src).GetAddressBytes().CopyTo(packet, 12);
        IPAddress.Parse(dst).GetAddressBytes().CopyTo(packet, 16);
        segment.CopyTo(packet, 20);
        uint sum = 0;
        for (var i = 0; i + 1 < 20; i += 2) sum += (uint)((packet[i] << 8) | packet[i + 1]);
        while ((sum >> 16) != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        var checksum = (ushort)~sum;
        packet[10] = (byte)(checksum >> 8); packet[11] = (byte)checksum;
        return packet;
    }
}
