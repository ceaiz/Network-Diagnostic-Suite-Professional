using System.Net;
using System.Text;
using NetworkDiagnostic.Network;
using PacketDotNet;
using Xunit;
using static UnitTests.PacketDecoderTests;

namespace UnitTests;

/// <summary>
/// v2.5.0 Phase 1 regression fixtures for the confirmed decoder bug: on
/// Amir's machine the capture delivered bare IP packets that were parsed as
/// Ethernet frames, so Source/Destination rendered as MAC-like hex strings
/// of the IP header (destinations began "45-00-00-28-…", the IPv4
/// version/TOS/total-length bytes) and every protocol showed "Other".
/// These tests pin the byte-level behaviour for both frame types, including
/// the exact 45-00-00-28 pattern from the user's screenshot.
/// </summary>
public sealed class PacketDecoderLinkTypeTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 24, 20, 0, 0, TimeSpan.Zero);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    /// <summary>The screenshot packet: IPv4/TCP, total length 0x28 (40),
    /// i.e. the frame literally starts 45 00 00 28.</summary>
    private static byte[] ScreenshotPacket() => IPv4(6, Tcp(51000, 443, 0x12), src: "192.168.1.10", dst: "1.1.1.1");

    [Fact]
    public void ScreenshotFixture_StartsWith_45_00_00_28()
    {
        var ip = ScreenshotPacket();
        Assert.Equal(40, ip.Length);
        Assert.Equal(new byte[] { 0x45, 0x00, 0x00, 0x28 }, ip[..4]);
    }

    [Fact]
    public void RawIp_ScreenshotPacket_ShowsRealAddressesAndHttps()
    {
        var packet = PacketDecoder.Decode(ScreenshotPacket(), LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal("192.168.1.10", packet.SourceAddress);
        Assert.Equal("1.1.1.1", packet.DestinationAddress);
        Assert.Equal(51000, packet.SourcePort);
        Assert.Equal(443, packet.DestinationPort);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
        Assert.Equal(40, packet.Length);
    }

    [Fact]
    public void RawIp_MislabelledAsEthernet_StillShowsRealAddresses()
    {
        // The exact v2.4.0 failure: the same bytes handed to the Ethernet
        // decoder produced DestinationAddress "45-00-00-28-…" and protocol
        // Other. The decoder must now recognise the raw-IP frame.
        var packet = PacketDecoder.Decode(ScreenshotPacket(), LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal("192.168.1.10", packet.SourceAddress);
        Assert.Equal("1.1.1.1", packet.DestinationAddress);
        Assert.Equal(51000, packet.SourcePort);
        Assert.Equal(443, packet.DestinationPort);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Link.Detected");
    }

    [Fact]
    public void EthernetWrapped_ScreenshotPacket_SameResult()
    {
        var frame = Ethernet(ScreenshotPacket(), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal("192.168.1.10", packet.SourceAddress);
        Assert.Equal("1.1.1.1", packet.DestinationAddress);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Ethernet.EtherType");
    }

    [Fact]
    public void RawIp_UdpDns_ResolvesDnsAndQueryName()
    {
        var ip = IPv4(17, Udp(53000, 53, BuildDnsQuery("example.com", 1)), dst: "8.8.8.8");
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Dns, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Dns.QueryName" && d.Value == "example.com");
    }

    [Fact]
    public void RawIp_IcmpEcho_ResolvesIcmp()
    {
        var icmp = new byte[] { 8, 0, 0, 0, 0, 1, 0, 1, 0xAA, 0xBB };
        var ip = IPv4(1, icmp, dst: "8.8.8.8");
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Icmp, packet.Protocol);
        Assert.Equal("8.8.8.8", packet.DestinationAddress);
        Assert.Contains(packet.Details, d => d.Name == "Icmp.Type" && d.Value == "8");
    }

    [Fact]
    public void RawIp_HttpGet_ResolvesHttpAndHost()
    {
        var ip = IPv4(6, Tcp(51000, 80, 0x18,
            Encoding.ASCII.GetBytes("GET /index HTTP/1.1\r\nHost: example.org\r\n\r\n")), dst: "93.184.216.34");
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Http, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Http.Method" && d.Value == "GET");
        Assert.Contains(packet.Details, d => d.Name == "Http.Host" && d.Value == "example.org");
    }

    [Fact]
    public void NullHeader_IPv4Tcp_DecodesAfterFamilyHeader()
    {
        var frame = new List<byte> { 0x02, 0x00, 0x00, 0x00 }; // AF_INET, DLT_NULL style
        frame.AddRange(ScreenshotPacket());
        var packet = PacketDecoder.Decode([.. frame], LinkFrameKind.NullHeader, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal("192.168.1.10", packet.SourceAddress);
        Assert.Equal("1.1.1.1", packet.DestinationAddress);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
    }

    [Fact]
    public void Ethernet_UnknownEtherType_NonIpPayload_StaysOther()
    {
        // LLDP (0x88CC) with a payload that does not start with an IP header.
        var payload = new byte[40];
        payload[0] = 0x01; payload[1] = 0x02;
        var frame = Ethernet(payload, 0x88CC);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Other, packet.Protocol);
        Assert.Equal("AA-BB-CC-DD-EE-FF", packet.DestinationAddress);
    }

    [Fact]
    public void Ethernet_UnknownEtherType_IpLikeStartButWrongLength_StaysOther()
    {
        // Starts 0x45 but the embedded total length (100) does not equal the
        // frame payload length — not a self-consistent raw-IP packet.
        var payload = IPv4(6, Tcp(51000, 443, 0x12));
        payload[2] = 0x00; payload[3] = 0x64;
        var frame = Ethernet(payload, 0x88CC);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Other, packet.Protocol);
    }

    [Fact]
    public void IPv6_HopByHopHeader_Tcp443_ResolvesHttps()
    {
        var tcp = Tcp(40000, 443, 0x02);
        var hopByHop = new byte[] { 6, 0, 0, 0, 0, 0, 0, 0 }; // next=TCP, len 0 → 8 bytes
        var payload = new List<byte>();
        payload.AddRange(hopByHop);
        payload.AddRange(tcp);
        var packetBytes = new List<byte>
        {
            0x60, 0, 0, 0,
            (byte)(payload.Count >> 8), (byte)payload.Count,
            0, // next header: hop-by-hop
            128,
        };
        packetBytes.AddRange(IPAddress.Parse("2001:db8::1").GetAddressBytes());
        packetBytes.AddRange(IPAddress.Parse("2001:db8::2").GetAddressBytes());
        packetBytes.AddRange(payload);
        var frame = Ethernet([.. packetBytes], 0x86DD);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, _ => false);
        Assert.NotNull(packet);
        Assert.Equal("2001:db8::1", packet.SourceAddress);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Ip.ExtensionHeaders");
    }

    [Theory]
    [InlineData(LinkLayers.Raw, LinkFrameKind.RawIp)]          // LINKTYPE_RAW = 101
    [InlineData(LinkLayers.RawLegacy, LinkFrameKind.RawIp)]    // DLT_RAW = 12 (the v2.4.0 miss)
    [InlineData(LinkLayers.Null, LinkFrameKind.NullHeader)]    // DLT_NULL = 0
    [InlineData(LinkLayers.Loop, LinkFrameKind.NullHeader)]    // DLT_LOOP = 108
    [InlineData(LinkLayers.Ethernet, LinkFrameKind.Ethernet)]
    [InlineData(LinkLayers.Ieee80211, LinkFrameKind.Ethernet)]
    public void MapLinkKind_MapsDriverValues(LinkLayers link, LinkFrameKind expected)
    {
        Assert.Equal(expected, LiveCaptureService.MapLinkKind(link));
    }
}

public sealed class LiveCaptureFailureTests
{
    [Fact]
    public async Task StartAsync_HostNameInterface_NeverThrows_AndReportsClassifiedFailure()
    {
        // "soft98.ir" is what Amir typed into the Interface field in 2.4.0:
        // not an IP, not a device. The start must fail (or auto-select) with
        // a classified failure — never an unclassified raw exception, and
        // never a silent success.
        using var service = new LiveCaptureService();
        await service.StartAsync("soft98.ir");
        if (!service.IsRunning)
        {
            Assert.NotEqual(CaptureFailureKind.None, service.FailureKind);
            Assert.False(string.IsNullOrWhiteSpace(service.LastErrorDetail));
        }
        else
        {
            // Auto-selection recovered the start (possible where a raw-socket
            // backend can bind without a driver): the interface in use must
            // be a real local address, not the host name.
            Assert.NotNull(service.ActiveInterface);
            Assert.True(IPAddress.TryParse(service.ActiveInterface, out _));
            await service.StopAsync();
        }
    }

    [Fact]
    public async Task StartAsync_IpInterface_NeverThrows()
    {
        using var service = new LiveCaptureService();
        await service.StartAsync("192.0.2.1"); // TEST-NET-1, never a local device
        if (!service.IsRunning)
        {
            Assert.NotEqual(CaptureFailureKind.None, service.FailureKind);
        }
        else
        {
            await service.StopAsync();
        }
    }

    [Fact]
    public void ResolveDefaultInterface_ReturnsParseableIp()
    {
        var value = LiveCaptureService.ResolveDefaultInterface();
        Assert.True(IPAddress.TryParse(value, out _));
    }
}

public sealed class PacketCsvExporterTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 24, 20, 15, 30, 250, TimeSpan.Zero);

    private static DecodedPacket Packet(string? processSafe = null) => new(
        Ts, "192.168.1.10", "1.1.1.1", 51000, 443, TrafficProtocol.Https, 40, true, [],
        IPAddress.Parse("192.168.1.10"), IPAddress.Parse("1.1.1.1"));

    [Fact]
    public void ToCsv_WritesHeaderAndRow()
    {
        var csv = PacketCsvExporter.ToCsv([new PacketExportRow(Packet(), "chrome")]);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(PacketCsvExporter.Header, lines[0]);
        Assert.Equal("2026-11-24T20:15:30.250Z,192.168.1.10,51000,1.1.1.1,443,Https,40,Out,chrome,", lines[1]);
    }

    /// <summary>v2.8.0 (item 21): the Info column carries the application
    /// dissection summary; for a DNS packet that includes the query name —
    /// the owner's 2.6-era export had no Info column and no DNS names.</summary>
    [Fact]
    public void ToCsv_DnsPacket_InfoColumnContainsQueryName()
    {
        var dns = new AppProtocolInfo(AppProtocolKind.Dns, new DnsInfo(
            TransactionId: 0x1234, IsResponse: false, ResponseCode: 0, ResponseCodeName: "NoError",
            QueryName: "example.org", QueryType: 1, QueryTypeName: "A", Answers: []), null, null);
        var packet = new DecodedPacket(Ts, "192.168.1.10", "1.1.1.1", 53000, 53,
            TrafficProtocol.Dns, 40, true, [], IPAddress.Parse("192.168.1.10"), IPAddress.Parse("1.1.1.1"),
            AppInfo: dns);
        var csv = PacketCsvExporter.ToCsv([new PacketExportRow(packet, null)]);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.EndsWith(",Info", lines[0]);
        // Info is the last column: the row ends with the DNS summary incl. the query name.
        Assert.EndsWith(",DNS example.org A", lines[1]);
        Assert.Contains("example.org", lines[1]);
    }

    [Fact]
    public void ToCsv_EscapesProcessNamesWithCommasAndQuotes()
    {
        var csv = PacketCsvExporter.ToCsv([new PacketExportRow(Packet(), "weird,\"proc\"")]);
        Assert.Contains("\"weird,\"\"proc\"\"\"", csv);
    }

    [Fact]
    public void ToCsv_NullPortsAndProcess_AreEmptyFields()
    {
        var packet = new DecodedPacket(Ts, "AA-BB-CC-DD-EE-FF", "11-22-33-44-55-66", null, null,
            TrafficProtocol.Arp, 42, false, [], null, null);
        var csv = PacketCsvExporter.ToCsv([new PacketExportRow(packet, null)]);
        Assert.Contains(",AA-BB-CC-DD-EE-FF,,11-22-33-44-55-66,,Arp,42,In,", csv);
    }
}
