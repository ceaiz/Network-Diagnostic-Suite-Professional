using System.Buffers.Binary;
using System.Net;
using System.Text;
using NetworkDiagnostic.Network;
using Xunit;
using static UnitTests.PacketDecoderTests;

namespace UnitTests;

/// <summary>
/// v2.6.0 Phase 1 fixtures: typed application parsers (DNS/HTTP/TLS), the
/// dissection tree, raw-byte retention, conversations, stream reconstruction
/// and pcapng save/open — all byte-level, in the style of
/// PacketDecoderLinkTypeTests / TrafficInspectorTests.
/// </summary>
public sealed class AppProtocolParserTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    // ------------------------------------------------------------ fixtures

    internal static byte[] BuildDnsResponse()
    {
        var msg = new List<byte>
        {
            0x12, 0x34,             // id
            0x81, 0x80,             // flags: response, no error
            0x00, 0x01,             // qd
            0x00, 0x02,             // an
            0x00, 0x00, 0x00, 0x00, // ns, ar
        };
        foreach (var label in "example.com".Split('.'))
        {
            msg.Add((byte)label.Length);
            msg.AddRange(Encoding.ASCII.GetBytes(label));
        }
        msg.Add(0);
        msg.AddRange([0x00, 0x01, 0x00, 0x01]); // A, IN
        // Answer 1: name = pointer to offset 12, A, IN, TTL 300, 93.184.216.34
        msg.AddRange([0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x01, 0x2C, 0x00, 0x04, 93, 184, 216, 34]);
        // Answer 2: same pointer, A, IN, TTL 300, 93.184.216.35
        msg.AddRange([0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x01, 0x2C, 0x00, 0x04, 93, 184, 216, 35]);
        return [.. msg];
    }

    internal static byte[] BuildClientHelloWithExtensions(string host)
    {
        var hostBytes = Encoding.ASCII.GetBytes(host);
        var extensions = new List<byte>();

        // server_name (0)
        var sniData = new List<byte>();
        var entryLen = 1 + 2 + hostBytes.Length;
        sniData.Add((byte)(entryLen >> 8)); sniData.Add((byte)entryLen);
        sniData.Add(0);
        sniData.Add((byte)(hostBytes.Length >> 8)); sniData.Add((byte)hostBytes.Length);
        sniData.AddRange(hostBytes);
        extensions.AddRange([0x00, 0x00, (byte)(sniData.Count >> 8), (byte)sniData.Count]);
        extensions.AddRange(sniData);

        // supported_versions (43): TLS 1.3, TLS 1.2
        var versionsData = new List<byte> { 0x04, 0x03, 0x04, 0x03, 0x03 };
        extensions.AddRange([0x00, 0x2B, (byte)(versionsData.Count >> 8), (byte)versionsData.Count]);
        extensions.AddRange(versionsData);

        // ALPN (16): h2, http/1.1
        var alpnData = new List<byte>();
        var alpnList = new List<byte> { 0x02, (byte)'h', (byte)'2', 0x08 };
        alpnList.AddRange(Encoding.ASCII.GetBytes("http/1.1"));
        alpnData.Add((byte)(alpnList.Count >> 8)); alpnData.Add((byte)alpnList.Count);
        alpnData.AddRange(alpnList);
        extensions.AddRange([0x00, 0x10, (byte)(alpnData.Count >> 8), (byte)alpnData.Count]);
        extensions.AddRange(alpnData);

        var body = new List<byte>();
        body.AddRange([0x03, 0x03]); // legacy version TLS 1.2
        body.AddRange(new byte[32]); // random
        body.Add(0); // session id len
        body.AddRange([0x00, 0x02, 0x13, 0x01]); // cipher suites
        body.AddRange([0x01, 0x00]); // compression
        body.Add((byte)(extensions.Count >> 8)); body.Add((byte)extensions.Count);
        body.AddRange(extensions);

        var handshake = new List<byte> { 0x01, 0x00, (byte)(body.Count >> 8), (byte)body.Count };
        handshake.AddRange(body);
        var record = new List<byte> { 0x16, 0x03, 0x01, (byte)(handshake.Count >> 8), (byte)handshake.Count };
        record.AddRange(handshake);
        return [.. record];
    }

    internal static byte[] BuildServerHello()
    {
        var extensions = new List<byte>();
        // supported_versions (43): single selected version TLS 1.3
        extensions.AddRange([0x00, 0x2B, 0x00, 0x02, 0x03, 0x04]);
        var body = new List<byte>();
        body.AddRange([0x03, 0x03]); // legacy version
        body.AddRange(new byte[32]); // random
        body.Add(0); // session id len
        body.AddRange([0x13, 0x01]); // cipher suite
        body.Add(0); // compression
        body.Add((byte)(extensions.Count >> 8)); body.Add((byte)extensions.Count);
        body.AddRange(extensions);
        var handshake = new List<byte> { 0x02, 0x00, (byte)(body.Count >> 8), (byte)body.Count };
        handshake.AddRange(body);
        var record = new List<byte> { 0x16, 0x03, 0x03, (byte)(handshake.Count >> 8), (byte)handshake.Count };
        record.AddRange(handshake);
        return [.. record];
    }

    // ------------------------------------------------------------ DNS

    [Fact]
    public void Dns_ResponseWithCompression_ParsesQuestionAndAnswers()
    {
        var info = DnsMessageParser.Parse(BuildDnsResponse());
        Assert.NotNull(info);
        Assert.Equal(0x1234, info.TransactionId);
        Assert.True(info.IsResponse);
        Assert.Equal(0, info.ResponseCode);
        Assert.Equal("NoError", info.ResponseCodeName);
        Assert.Equal("example.com", info.QueryName);
        Assert.Equal("A", info.QueryTypeName);
        Assert.Equal(2, info.Answers.Count);
        Assert.Equal("A", info.Answers[0].TypeName);
        Assert.Equal("93.184.216.34", info.Answers[0].Data);
        Assert.Equal(300u, info.Answers[0].Ttl);
        Assert.Equal("93.184.216.35", info.Answers[1].Data);
    }

    [Fact]
    public void Dns_PointerLoop_ReturnsNullOrNoName_NeverThrows()
    {
        // Question name at offset 12 is a pointer to itself.
        var msg = new List<byte> { 0x00, 0x01, 0x81, 0x80, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01 };
        var info = DnsMessageParser.Parse([.. msg]);
        Assert.True(info is null || info.QueryName is null);
    }

    [Fact]
    public void Dns_ViaDecoder_AttachesAppInfo_AndKeepsLegacyDetails()
    {
        var ip = IPv4(17, Udp(53, 53000, BuildDnsResponse()), src: "8.8.8.8", dst: "192.168.1.10");
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.NotNull(packet.AppInfo);
        Assert.Equal(AppProtocolKind.Dns, packet.AppInfo.Kind);
        Assert.Equal("example.com", packet.AppInfo.Dns?.QueryName);
        Assert.Equal(2, packet.AppInfo.Dns?.Answers.Count);
        Assert.Contains(packet.Details, d => d.Name == "Dns.QueryName" && d.Value == "example.com");
    }

    // ------------------------------------------------------------ HTTP

    [Fact]
    public void Http_Request_ParsesMethodUriAndHost()
    {
        var info = HttpMessageParser.Parse(Encoding.ASCII.GetBytes("GET /index.html?q=1 HTTP/1.1\r\nHost: example.org\r\nAccept: */*\r\n\r\n"));
        Assert.NotNull(info);
        Assert.False(info.IsResponse);
        Assert.Equal("GET", info.Method);
        Assert.Equal("/index.html?q=1", info.RequestUri);
        Assert.Equal("example.org", info.Host);
        Assert.Null(info.StatusCode);
    }

    [Fact]
    public void Http_Response_ParsesStatusLineAndCode()
    {
        var info = HttpMessageParser.Parse(Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n"));
        Assert.NotNull(info);
        Assert.True(info.IsResponse);
        Assert.Equal(404, info.StatusCode);
        Assert.Equal("HTTP/1.1 404 Not Found", info.StatusLine);
        Assert.Null(info.Method);
    }

    [Fact]
    public void Http_ViaDecoder_AttachesAppInfo()
    {
        var ip = IPv4(6, Tcp(80, 51000, 0x18, Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n\r\n")), src: "93.184.216.34", dst: "192.168.1.10");
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(AppProtocolKind.Http, packet.AppInfo?.Kind);
        Assert.Equal(200, packet.AppInfo?.Http?.StatusCode);
        Assert.Contains(packet.Details, d => d.Name == "Http.Response" && d.Value == "HTTP/1.1 200 OK");
    }

    [Fact]
    public void Http_NonHttpPayload_ReturnsNull()
    {
        Assert.Null(HttpMessageParser.Parse(new byte[] { 0x16, 0x03, 0x01, 0x00, 0x2A, 0xFF, 0x00 }));
        Assert.Null(HttpMessageParser.Parse(Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH_9.0\r\n")));
    }

    // ------------------------------------------------------------ TLS

    [Fact]
    public void Tls_ClientHello_ParsesSniVersionsAndAlpn()
    {
        var info = TlsHandshakeParser.Parse(BuildClientHelloWithExtensions("example.com"));
        Assert.NotNull(info);
        Assert.True(info.IsClientHello);
        Assert.Equal("example.com", info.ServerName);
        Assert.Equal("TLS 1.2", info.LegacyVersion);
        Assert.Equal(["TLS 1.3", "TLS 1.2"], info.SupportedVersions);
        Assert.Equal(["h2", "http/1.1"], info.AlpnProtocols);
    }

    [Fact]
    public void Tls_ServerHello_ParsesSelectedVersion()
    {
        var info = TlsHandshakeParser.Parse(BuildServerHello());
        Assert.NotNull(info);
        Assert.False(info.IsClientHello);
        Assert.Equal("TLS 1.3", info.SelectedVersion);
    }

    [Fact]
    public void Tls_TruncatedHello_ReturnsNullOrPartial_NeverThrows()
    {
        var hello = BuildClientHelloWithExtensions("example.com");
        for (var cut = 0; cut < hello.Length; cut++)
        {
            _ = TlsHandshakeParser.Parse(hello.AsSpan(0, cut));
        }
        Assert.Null(TlsHandshakeParser.Parse(ReadOnlySpan<byte>.Empty));
        Assert.Null(TlsHandshakeParser.Parse(new byte[] { 0x16, 0x03 }));
    }

    [Fact]
    public void Tls_ViaDecoder_AttachesAppInfo_AndKeepsSniDetail()
    {
        var frame = Ethernet(IPv4(6, Tcp(51001, 443, 0x18, BuildClientHelloWithExtensions("example.com"))), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(AppProtocolKind.Tls, packet.AppInfo?.Kind);
        Assert.Equal("example.com", packet.AppInfo?.Tls?.ServerName);
        Assert.Contains(packet.Details, d => d.Name == "Tls.ServerName" && d.Value == "example.com");
    }
}

public sealed class RawRetentionTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    [Fact]
    public void DecodedPacket_RetainsRawFrameAndKind()
    {
        var frame = Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(LinkFrameKind.Ethernet, packet.LinkKind);
        Assert.True(frame.AsSpan().SequenceEqual(packet.RawFrame.Span));
    }

    [Fact]
    public void DecodedPacket_MislabelledRawIp_StoresRawIpKind()
    {
        var ip = IPv4(6, Tcp(51000, 443, 0x12), src: "192.168.1.10", dst: "1.1.1.1");
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(LinkFrameKind.RawIp, packet.LinkKind);
        Assert.True(ip.AsSpan().SequenceEqual(packet.RawFrame.Span));
    }

    [Fact]
    public void DecodedPacket_OversizedFrame_RawIsCapped_LengthKeepsWireLength()
    {
        var payload = new byte[20_000];
        var frame = Ethernet(IPv4(17, Udp(1000, 2000, payload)), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(frame.Length, packet.Length);
        Assert.Equal(DecodedPacket.MaxRawFrameBytes, packet.RawFrame.Length);
    }

    [Fact]
    public void RingBuffer_TracksRetainedRawBytes()
    {
        var buffer = new PacketRingBuffer(100);
        var frame = Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal)!;
        buffer.Add(packet);
        buffer.Add(packet);
        Assert.Equal(2L * frame.Length, buffer.RetainedRawBytes);
        buffer.Clear();
        Assert.Equal(0, buffer.RetainedRawBytes);
    }
}

public sealed class DissectionTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    [Fact]
    public void Dissect_EthernetIPv4TcpHttp_HasExpectedTreeShape()
    {
        var frame = Ethernet(IPv4(6, Tcp(51000, 80, 0x18,
            Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: example.org\r\n\r\n")), dst: "93.184.216.34"), 0x0800);
        var root = PacketDissector.Dissect(frame, LinkFrameKind.Ethernet);
        Assert.NotNull(root);
        Assert.Equal("Frame", root.Name);
        Assert.Equal(0, root.Offset);
        Assert.Equal(frame.Length, root.Length);

        var ethernet = root.Child("Ethernet");
        Assert.NotNull(ethernet);
        Assert.Equal("AA-BB-CC-DD-EE-FF", ethernet.Child("Ethernet.DestinationMac")?.Value);
        Assert.Equal(14, ethernet.Length);

        var ipv4 = root.Child("Ipv4");
        Assert.NotNull(ipv4);
        Assert.Equal(14, ipv4.Offset);
        Assert.Equal("192.168.1.10", ipv4.Child("Ip.SourceAddress")?.Value);
        Assert.Equal("93.184.216.34", ipv4.Child("Ip.DestinationAddress")?.Value);
        Assert.Equal(20, ipv4.Length);

        var tcp = ipv4.Child("Tcp");
        Assert.NotNull(tcp);
        Assert.Equal(34, tcp.Offset);
        Assert.Equal("51000", tcp.Child("Tcp.SourcePort")?.Value);
        Assert.Equal("80", tcp.Child("Tcp.DestinationPort")?.Value);

        var payload = tcp.Child("Payload");
        Assert.NotNull(payload);
        Assert.Equal(54, payload.Offset);
        var http = payload.Child("Http");
        Assert.NotNull(http);
        Assert.Equal("GET", http.Child("Http.Method")?.Value);
        Assert.Equal("example.org", http.Child("Http.Host")?.Value);
    }

    [Fact]
    public void Dissect_MislabelledRawIp_HasNoEthernetNode_ButHasIpv4()
    {
        var ip = IPv4(6, Tcp(51000, 443, 0x12), src: "192.168.1.10", dst: "1.1.1.1");
        var root = PacketDissector.Dissect(ip, LinkFrameKind.Ethernet);
        Assert.NotNull(root);
        Assert.Null(root.Child("Ethernet"));
        var ipv4 = root.Child("Ipv4");
        Assert.NotNull(ipv4);
        Assert.Equal(0, ipv4.Offset);
        Assert.NotNull(ipv4.Child("Tcp"));
    }

    [Fact]
    public void Dissect_IPv6HopByHop_ShowsExtensionHeaderAndTcp()
    {
        var tcp = Tcp(40000, 443, 0x02);
        var payload = new List<byte> { 6, 0, 0, 0, 0, 0, 0, 0 };
        payload.AddRange(tcp);
        var packetBytes = new List<byte>
        {
            0x60, 0, 0, 0,
            (byte)(payload.Count >> 8), (byte)payload.Count,
            0, 128,
        };
        packetBytes.AddRange(IPAddress.Parse("2001:db8::1").GetAddressBytes());
        packetBytes.AddRange(IPAddress.Parse("2001:db8::2").GetAddressBytes());
        packetBytes.AddRange(payload);
        var root = PacketDissector.Dissect(Ethernet([.. packetBytes], 0x86DD), LinkFrameKind.Ethernet);
        Assert.NotNull(root);
        var ipv6 = root.Child("Ipv6");
        Assert.NotNull(ipv6);
        Assert.NotNull(ipv6.Child("Ipv6.HopByHopOptions"));
        var tcpNode = ipv6.Child("Tcp");
        Assert.NotNull(tcpNode);
        Assert.Equal(14 + 40 + 8, tcpNode.Offset);
    }

    [Fact]
    public void Dissect_UdpDns_ShowsDnsNodeWithAnswers()
    {
        var frame = Ethernet(IPv4(17, Udp(53, 53000, AppProtocolParserTests.BuildDnsResponse()), src: "8.8.8.8", dst: "192.168.1.10"), 0x0800);
        var root = PacketDissector.Dissect(frame, LinkFrameKind.Ethernet);
        Assert.NotNull(root);
        var dns = root.Find("Dns");
        Assert.NotNull(dns);
        Assert.Equal("example.com", dns.Child("Dns.QueryName")?.Value);
        Assert.Contains(dns.Children, c => c.Name == "Dns.Answer" && c.Value == "A 93.184.216.34");
    }

    [Fact]
    public void Dissect_FromDecodedPacket_UsesRetainedRawBytes()
    {
        var frame = Ethernet(IPv4(1, new byte[] { 8, 0, 0, 0, 0, 1, 0, 1 }), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        var root = PacketDissector.Dissect(packet);
        Assert.NotNull(root);
        var icmp = root.Find("Icmp");
        Assert.NotNull(icmp);
        Assert.Equal("8", icmp.Child("Icmp.Type")?.Value);
    }

    [Fact]
    public void Dissect_ArpFrame_HasArpNode()
    {
        var arp = new List<byte>();
        arp.AddRange([0x00, 0x01, 0x08, 0x00, 0x06, 0x04, 0x00, 0x01]); // htype, ptype, hlen, plen, request
        arp.AddRange(Mac("112233445566"));
        arp.AddRange(IPAddress.Parse("192.168.1.10").GetAddressBytes());
        arp.AddRange(Mac("000000000000"));
        arp.AddRange(IPAddress.Parse("192.168.1.1").GetAddressBytes());
        var root = PacketDissector.Dissect(Ethernet([.. arp], 0x0806), LinkFrameKind.Ethernet);
        Assert.NotNull(root);
        var arpNode = root.Child("Arp");
        Assert.NotNull(arpNode);
        Assert.Equal("Request (1)", arpNode.Child("Arp.Operation")?.Value);
        Assert.Equal("192.168.1.1", arpNode.Child("Arp.TargetIp")?.Value);
    }

    [Fact]
    public void Dissect_Garbage_ReturnsNullOrLinkOnly_NeverThrows()
    {
        Assert.Null(PacketDissector.Dissect(ReadOnlySpan<byte>.Empty, LinkFrameKind.Ethernet));
        Assert.Null(PacketDissector.Dissect(new byte[] { 0x01, 0x02 }, LinkFrameKind.RawIp));
        var root = PacketDissector.Dissect(Ethernet(new byte[40], 0x88CC), LinkFrameKind.Ethernet);
        Assert.NotNull(root); // Ethernet layer alone is a valid dissection
        Assert.Null(root.Child("Ipv4"));
    }
}

public sealed class ConversationAndStreamTests
{
    private static readonly DateTimeOffset Base = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    private static byte[] TcpSeq(int sport, int dport, uint seq, byte[] payload, byte flags = 0x18)
    {
        var seg = new List<byte>();
        seg.Add((byte)(sport >> 8)); seg.Add((byte)sport);
        seg.Add((byte)(dport >> 8)); seg.Add((byte)dport);
        seg.AddRange([(byte)(seq >> 24), (byte)(seq >> 16), (byte)(seq >> 8), (byte)seq]);
        seg.AddRange([0, 0, 0, 0]); // ack
        seg.Add(0x50);
        seg.Add(flags);
        seg.AddRange([0x20, 0x00]);
        seg.AddRange([0, 0, 0, 0]);
        seg.AddRange(payload);
        return [.. seg];
    }

    private static DecodedPacket DecodeRaw(byte[] ip, DateTimeOffset ts, string? process = null)
    {
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, ts, IsLocal);
        Assert.NotNull(packet);
        return process is null ? packet : packet with { ProcessName = process };
    }

    [Fact]
    public void Conversations_AggregateBothDirections_WithProcessAndDuration()
    {
        var p1 = DecodeRaw(IPv4(6, Tcp(51000, 443, 0x02), dst: "8.8.8.8"), Base, "chrome");
        var p2 = DecodeRaw(IPv4(6, Tcp(443, 51000, 0x12), src: "8.8.8.8", dst: "192.168.1.10"), Base.AddSeconds(2), "chrome");
        var p3 = DecodeRaw(IPv4(6, Tcp(51000, 443, 0x10), dst: "8.8.8.8"), Base.AddSeconds(5), "chrome");
        var other = DecodeRaw(IPv4(17, Udp(53000, 53, BuildDnsQuery("example.com", 1)), dst: "8.8.8.8"), Base, "svchost");

        var conversations = ConversationAggregator.Aggregate([p1, p2, p3, other]);
        Assert.Equal(2, conversations.Count);

        var tcp = conversations.Single(c => c.Key.Protocol == "TCP");
        Assert.Equal("192.168.1.10", tcp.Key.EndpointA); // canonical: ordinal-smaller address first
        Assert.Equal(51000, tcp.Key.PortA);
        Assert.Equal("8.8.8.8", tcp.Key.EndpointB);
        Assert.Equal(443, tcp.Key.PortB);
        Assert.Equal(2, tcp.PacketsAtoB);
        Assert.Equal(1, tcp.PacketsBtoA);
        Assert.Equal(p1.Length + p3.Length, tcp.BytesAtoB);
        Assert.Equal(p2.Length, tcp.BytesBtoA);
        Assert.Equal(3, tcp.TotalPackets);
        Assert.Equal(Base, tcp.FirstSeen);
        Assert.Equal(Base.AddSeconds(5), tcp.LastSeen);
        Assert.Equal(TimeSpan.FromSeconds(5), tcp.Duration);
        Assert.Equal("chrome", tcp.TopProcess);
        Assert.Equal(TrafficProtocol.Https, tcp.DominantProtocol);

        var dns = conversations.Single(c => c.Key.Protocol == "UDP");
        Assert.Equal(AppProtocolKind.Dns, dns.DominantAppProtocol);
        Assert.Equal("svchost", dns.TopProcess);
    }

    [Fact]
    public void TcpStream_OutOfOrderRetransmitAndOverlap_ReassemblesExactly()
    {
        byte[] Seg(uint seq, string text) => IPv4(6, TcpSeq(51000, 80, seq, Encoding.ASCII.GetBytes(text)), dst: "93.184.216.34");
        var packets = new List<DecodedPacket>
        {
            DecodeRaw(Seg(1007, "world!"), Base.AddSeconds(1)),       // second segment arrives first
            DecodeRaw(Seg(1000, "Hello, "), Base.AddSeconds(2)),      // first segment
            DecodeRaw(Seg(1000, "Hello, "), Base.AddSeconds(3)),      // retransmission
            DecodeRaw(Seg(1005, ", wor"), Base.AddSeconds(4)),        // overlapping segment (bytes 5-9 of the stream)
            DecodeRaw(IPv4(6, TcpSeq(80, 51000, 5000, Encoding.ASCII.GetBytes("OK")), src: "93.184.216.34", dst: "192.168.1.10"), Base.AddSeconds(5)),
        };
        var key = ConversationKey.FromPacket(packets[0], out _);
        var stream = StreamReconstructor.Reconstruct(key, packets);
        Assert.Equal("Hello, world!", Encoding.ASCII.GetString(stream.ForwardPayload.Span));
        Assert.Equal("OK", Encoding.ASCII.GetString(stream.ReversePayload.Span));
        Assert.Equal("Hello, world!", stream.ForwardText);
    }

    [Fact]
    public void TcpStream_HugeSequenceGap_TruncatesInsteadOfAllocatingTheGap()
    {
        // v2.9.0 (Part C, finding 9): the gap between two segments used
        // to be padded with new byte[gap] — two spoofed segments ~2 GB
        // apart in sequence space attempted a multi-GB allocation.
        // Reassembly now stops at an oversized gap.
        byte[] Seg(uint seq, string text) => IPv4(6, TcpSeq(51000, 80, seq, Encoding.ASCII.GetBytes(text)), dst: "93.184.216.34");
        var packets = new List<DecodedPacket>
        {
            DecodeRaw(Seg(1000, "Hello"), Base),
            DecodeRaw(Seg(1000 + 50_000_000, "far"), Base.AddSeconds(1)), // 50 MB gap
        };
        var key = ConversationKey.FromPacket(packets[0], out _);
        var stream = StreamReconstructor.Reconstruct(key, packets);
        Assert.Equal("Hello", stream.ForwardText);
        Assert.True(stream.ForwardPayload.Length <= StreamReconstructor.MaxStreamBytes);
    }

    [Fact]
    public void UdpStream_ConcatenatesDatagramsPerDirectionInOrder()
    {
        var p1 = DecodeRaw(IPv4(17, Udp(53000, 9999, Encoding.ASCII.GetBytes("AB")), dst: "8.8.8.8"), Base);
        var p2 = DecodeRaw(IPv4(17, Udp(9999, 53000, Encoding.ASCII.GetBytes("xy")), src: "8.8.8.8", dst: "192.168.1.10"), Base.AddSeconds(1));
        var p3 = DecodeRaw(IPv4(17, Udp(53000, 9999, Encoding.ASCII.GetBytes("CD")), dst: "8.8.8.8"), Base.AddSeconds(2));
        var key = ConversationKey.FromPacket(p1, out _);
        var stream = StreamReconstructor.Reconstruct(key, [p1, p2, p3]);
        Assert.Equal("ABCD", stream.ForwardText);
        Assert.Equal("xy", stream.ReverseText);
    }

    [Fact]
    public void ConversationsCsv_WritesHeaderAndRows_WithEscaping()
    {
        // v2.9.0 (Part B, item 10): the conversations/flows CSV export.
        var p1 = DecodeRaw(IPv4(6, Tcp(51000, 443, 0x02), dst: "8.8.8.8"), Base, "chrome, nightly");
        var p2 = DecodeRaw(IPv4(6, Tcp(443, 51000, 0x12), src: "8.8.8.8", dst: "192.168.1.10"), Base.AddSeconds(2), "chrome, nightly");
        var conversations = ConversationAggregator.Aggregate([p1, p2]);
        using var writer = new StringWriter();
        ConversationCsvExporter.WriteTo(writer, conversations);
        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal(ConversationCsvExporter.Header, lines[0].TrimEnd('\r'));
        // The process name contains a comma → RFC 4180 quoting applies.
        Assert.Contains("\"chrome, nightly\"", lines[1]);
        Assert.Contains("TCP,192.168.1.10,51000,8.8.8.8,443,1,1", lines[1]);
    }

    [Fact]
    public void StreamText_EscapesNonPrintables()
    {
        Assert.Equal("A\\x00\\xFF\\\\B\r\n", StreamText.Render(new byte[] { (byte)'A', 0x00, 0xFF, (byte)'\\', (byte)'B', (byte)'\r', (byte)'\n' }));
        Assert.Equal(string.Empty, StreamText.Render(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void ReconstructAll_GroupsByConversation()
    {
        var p1 = DecodeRaw(IPv4(17, Udp(53000, 9999, Encoding.ASCII.GetBytes("AB")), dst: "8.8.8.8"), Base);
        var p2 = DecodeRaw(IPv4(17, Udp(53001, 9999, Encoding.ASCII.GetBytes("ZZ")), dst: "8.8.4.4"), Base);
        var streams = StreamReconstructor.ReconstructAll([p1, p2]);
        Assert.Equal(2, streams.Count);
        Assert.Contains(streams, s => s.ForwardText == "AB");
        Assert.Contains(streams, s => s.ForwardText == "ZZ");
    }
}

public sealed class PcapNgTests
{
    private static readonly DateTimeOffset Ts = new DateTimeOffset(2026, 11, 26, 10, 30, 15, TimeSpan.Zero).AddMicroseconds(123456);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    private static DecodedPacket DecodeEth(byte[] frame) =>
        PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal)!;

    private static void AssertSamePacket(DecodedPacket expected, DecodedPacket actual)
    {
        Assert.Equal(expected.SourceAddress, actual.SourceAddress);
        Assert.Equal(expected.DestinationAddress, actual.DestinationAddress);
        Assert.Equal(expected.SourcePort, actual.SourcePort);
        Assert.Equal(expected.DestinationPort, actual.DestinationPort);
        Assert.Equal(expected.Protocol, actual.Protocol);
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.Timestamp, actual.Timestamp);
    }

    [Fact]
    public void RoundTrip_Ethernet_PacketsDecodeIdentically()
    {
        var frame = Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800);
        var original = DecodeEth(frame);
        var bytes = PcapNgWriter.ToBytes([original]);
        using var stream = new MemoryStream(bytes);
        var reopened = PcapNgReader.ReadPackets(stream, IsLocal);
        var packet = Assert.Single(reopened);
        AssertSamePacket(original, packet);
        Assert.Equal(LinkFrameKind.Ethernet, packet.LinkKind);
    }

    [Fact]
    public void RoundTrip_RawIp_PacketsDecodeIdentically()
    {
        var ip = IPv4(17, Udp(53000, 53, BuildDnsQuery("example.com", 1)), dst: "8.8.8.8");
        var original = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal)!;
        var bytes = PcapNgWriter.ToBytes([original]);
        using var stream = new MemoryStream(bytes);
        var raw = PcapNgReader.Read(stream);
        var packet = Assert.Single(raw);
        Assert.Equal(LinkFrameKind.RawIp, packet.Kind);
        Assert.Equal(PcapNgLinkTypes.Raw, packet.LinkType);
        Assert.Equal(Ts, packet.Timestamp);
        Assert.True(ip.AsSpan().SequenceEqual(packet.Data.Span));

        using var stream2 = new MemoryStream(bytes);
        var reopened = PcapNgReader.ReadPackets(stream2, IsLocal);
        AssertSamePacket(original, Assert.Single(reopened));
    }

    [Fact]
    public void RoundTrip_MixedLinkKinds_UsesMultipleInterfaces()
    {
        var eth = DecodeEth(Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800));
        var rawIp = PacketDecoder.Decode(IPv4(6, Tcp(51000, 443, 0x12), dst: "1.1.1.1"), LinkFrameKind.RawIp, Ts, IsLocal)!;
        var bytes = PcapNgWriter.ToBytes([eth, rawIp, eth]);
        using var stream = new MemoryStream(bytes);
        var packets = PcapNgReader.Read(stream);
        Assert.Equal(3, packets.Count);
        Assert.Equal(LinkFrameKind.Ethernet, packets[0].Kind);
        Assert.Equal(LinkFrameKind.RawIp, packets[1].Kind);
        Assert.Equal(LinkFrameKind.Ethernet, packets[2].Kind);
    }

    [Fact]
    public void Reader_BigEndianFile_Parses()
    {
        var ip = IPv4(6, Tcp(51000, 443, 0x12), dst: "1.1.1.1");
        var bytes = BuildBigEndianPcapNg(ip, PcapNgLinkTypes.Raw);
        using var stream = new MemoryStream(bytes);
        var packets = PcapNgReader.Read(stream);
        var packet = Assert.Single(packets);
        Assert.Equal(LinkFrameKind.RawIp, packet.Kind);
        Assert.True(ip.AsSpan().SequenceEqual(packet.Data.Span));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(1.5), packet.Timestamp);
    }

    [Fact]
    public void Reader_TruncatedOrGarbage_ThrowsTypedError()
    {
        var bytes = PcapNgWriter.ToBytes([DecodeEth(Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800))]);
        foreach (var cut in new[] { 5, 20, bytes.Length / 2, bytes.Length - 1 })
        {
            using var stream = new MemoryStream(bytes[..cut]);
            Assert.Throws<PcapNgFormatException>(() => PcapNgReader.Read(stream));
        }
        using var garbage = new MemoryStream(new byte[64]);
        Assert.Throws<PcapNgFormatException>(() => PcapNgReader.Read(garbage));
        using var empty = new MemoryStream([]);
        Assert.Throws<PcapNgFormatException>(() => PcapNgReader.Read(empty));
    }

    [Fact]
    public void Reader_UnknownBlockType_IsSkipped()
    {
        var original = DecodeEth(Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800));
        var bytes = PcapNgWriter.ToBytes([original]);
        // Insert a custom unknown block (type 0x00000BAD) right after the SHB (28 bytes).
        var custom = new List<byte>();
        var body = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var total = 12 + body.Length;
        custom.AddRange([0xAD, 0x0B, 0x00, 0x00]); // type 0x00000BAD little-endian
        custom.AddRange([(byte)total, 0, 0, 0]);
        custom.AddRange(body);
        custom.AddRange([(byte)total, 0, 0, 0]);
        var spliced = new List<byte>();
        spliced.AddRange(bytes[..28]);
        spliced.AddRange(custom);
        spliced.AddRange(bytes[28..]);
        using var stream = new MemoryStream([.. spliced]);
        var packets = PcapNgReader.Read(stream);
        Assert.Single(packets);
    }

    private static byte[] BuildBigEndianPcapNg(byte[] packet, ushort linkType)
    {
        using var stream = new MemoryStream();
        void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); stream.Write(b); }
        void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); stream.Write(b); }

        // SHB (28 bytes)
        U32(0x0A0D0D0A); U32(28); U32(0x1A2B3C4D); U16(1); U16(0);
        Span<byte> neg = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(neg, -1); stream.Write(neg);
        U32(28);
        // IDB (20 bytes)
        U32(1); U32(20); U16(linkType); U16(0); U32(65535); U32(20);
        // EPB: timestamp 1.5 s past epoch = 1,500,000 microseconds
        var padded = (packet.Length + 3) & ~3;
        var epbTotal = (uint)(12 + 20 + padded);
        U32(6); U32(epbTotal); U32(0); U32(0); U32(1_500_000); U32((uint)packet.Length); U32((uint)packet.Length);
        stream.Write(packet, 0, packet.Length);
        for (var i = packet.Length; i < padded; i++) stream.WriteByte(0);
        U32(epbTotal);
        return stream.ToArray();
    }
}

public sealed class DeepAnalysisFuzzTests
{
    [Fact]
    public void Fuzz_MutatedFixtures_NeverThrow()
    {
        var fixtures = new List<byte[]>
        {
            AppProtocolParserTests.BuildDnsResponse(),
            BuildDnsQuery("example.com", 1),
            Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: example.org\r\n\r\n"),
            Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\nabc"),
            AppProtocolParserTests.BuildClientHelloWithExtensions("example.com"),
            AppProtocolParserTests.BuildServerHello(),
            Ethernet(IPv4(6, Tcp(51000, 80, 0x18, Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n\r\n"))), 0x0800),
            Ethernet(IPv4(17, Udp(53, 53000, AppProtocolParserTests.BuildDnsResponse()), src: "8.8.8.8", dst: "192.168.1.10"), 0x0800),
        };
        var rng = new Random(20261126);
        foreach (var fixture in fixtures)
        {
            for (var i = 0; i < 400; i++)
            {
                var mutated = (byte[])fixture.Clone();
                var mutations = rng.Next(1, 9);
                for (var m = 0; m < mutations; m++)
                {
                    mutated[rng.Next(mutated.Length)] = (byte)rng.Next(256);
                }
                var cut = rng.Next(mutated.Length + 1);
                var slice = mutated.AsSpan(0, cut);
                _ = DnsMessageParser.Parse(slice);
                _ = HttpMessageParser.Parse(slice);
                _ = TlsHandshakeParser.Parse(slice);
                _ = AppProtocolParser.ParseForPorts(true, 51000, 53, slice);
                _ = AppProtocolParser.ParseForPorts(false, 53, 53000, slice);
                _ = AppProtocolParser.ParseForPorts(true, 51000, 443, slice);
                _ = AppProtocolParser.ParseForPorts(true, 51000, 80, slice);
                _ = PacketDissector.Dissect(slice, LinkFrameKind.Ethernet);
                _ = PacketDissector.Dissect(slice, LinkFrameKind.RawIp);
                _ = PacketDissector.Dissect(slice, LinkFrameKind.NullHeader);
                _ = PacketDecoder.Decode(slice, LinkFrameKind.Ethernet, DateTimeOffset.UtcNow, static _ => false);
            }
        }
    }

    [Fact]
    public void Fuzz_MutatedPcapNg_OnlyTypedException()
    {
        var packet = PacketDecoder.Decode(
            Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800),
            LinkFrameKind.Ethernet, DateTimeOffset.UtcNow, static _ => false)!;
        var file = PcapNgWriter.ToBytes([packet, packet]);
        var rng = new Random(777);
        for (var i = 0; i < 600; i++)
        {
            var mutated = (byte[])file.Clone();
            var mutations = rng.Next(1, 9);
            for (var m = 0; m < mutations; m++)
            {
                mutated[rng.Next(mutated.Length)] = (byte)rng.Next(256);
            }
            var cut = rng.Next(mutated.Length + 1);
            using var stream = new MemoryStream(mutated[..cut]);
            var exception = Record.Exception(() => PcapNgReader.Read(stream));
            Assert.True(exception is null or PcapNgFormatException,
                $"unexpected exception type: {exception?.GetType().FullName}: {exception?.Message}");
        }
    }
}
