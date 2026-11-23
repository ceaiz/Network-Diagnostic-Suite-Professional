using System.Net;
using System.Text;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

public sealed class PacketDecoderTests
{
    private static readonly DateTimeOffset Ts = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
    private static bool IsLocal(IPAddress ip) => ip.ToString() == "192.168.1.10";

    internal static byte[] Mac(string hex) => Convert.FromHexString(hex);

    internal static byte[] Ethernet(byte[] payload, ushort etherType)
    {
        var frame = new List<byte>();
        frame.AddRange(Mac("AABBCCDDEEFF"));
        frame.AddRange(Mac("112233445566"));
        frame.Add((byte)(etherType >> 8));
        frame.Add((byte)etherType);
        frame.AddRange(payload);
        return [.. frame];
    }

    internal static byte[] IPv4(byte protocol, byte[] payload, string src = "192.168.1.10", string dst = "8.8.8.8", byte ttl = 64)
    {
        var packet = new List<byte>();
        var total = 20 + payload.Length;
        packet.Add(0x45);
        packet.Add(0);
        packet.Add((byte)(total >> 8));
        packet.Add((byte)total);
        packet.AddRange([0x12, 0x34]); // identification
        packet.AddRange([0x40, 0x00]); // DF, fragment 0
        packet.Add(ttl);
        packet.Add(protocol);
        packet.AddRange([0, 0]); // checksum (decoder does not verify)
        packet.AddRange(IPAddress.Parse(src).GetAddressBytes());
        packet.AddRange(IPAddress.Parse(dst).GetAddressBytes());
        packet.AddRange(payload);
        return [.. packet];
    }

    internal static byte[] Tcp(int sport, int dport, byte flags, byte[]? payload = null)
    {
        payload ??= [];
        var seg = new List<byte>();
        seg.Add((byte)(sport >> 8)); seg.Add((byte)sport);
        seg.Add((byte)(dport >> 8)); seg.Add((byte)dport);
        seg.AddRange([0, 0, 0, 42]); // seq
        seg.AddRange([0, 0, 0, 7]);  // ack
        seg.Add(0x50); // data offset 20
        seg.Add(flags);
        seg.AddRange([0x20, 0x00]); // window 8192
        seg.AddRange([0, 0, 0, 0]); // checksum + urgent
        seg.AddRange(payload);
        return [.. seg];
    }

    internal static byte[] Udp(int sport, int dport, byte[] payload)
    {
        var seg = new List<byte>();
        seg.Add((byte)(sport >> 8)); seg.Add((byte)sport);
        seg.Add((byte)(dport >> 8)); seg.Add((byte)dport);
        var len = 8 + payload.Length;
        seg.Add((byte)(len >> 8)); seg.Add((byte)len);
        seg.AddRange([0, 0]);
        seg.AddRange(payload);
        return [.. seg];
    }

    [Fact]
    public void Decode_EthernetIPv4Tcp443_IsHttpsWithDetails()
    {
        var frame = Ethernet(IPv4(6, Tcp(51000, 443, 0x12)), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal("192.168.1.10", packet.SourceAddress);
        Assert.Equal("8.8.8.8", packet.DestinationAddress);
        Assert.Equal(51000, packet.SourcePort);
        Assert.Equal(443, packet.DestinationPort);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
        Assert.True(packet.IsOutbound);
        Assert.Equal(frame.Length, packet.Length);
        Assert.Equal(Ts, packet.Timestamp);
        Assert.Contains(packet.Details, d => d.Name == "Tcp.Flags" && d.Value.Contains("SYN"));
        Assert.Contains(packet.Details, d => d.Name == "Ip.Ttl" && d.Value == "64");
        Assert.Contains(packet.Details, d => d.Name == "Ethernet.EtherType");
    }

    [Fact]
    public void Decode_UdpDnsQuery_ExtractsQName()
    {
        var dns = BuildDnsQuery("example.com", 1);
        var frame = Ethernet(IPv4(17, Udp(53000, 53, dns), dst: "8.8.8.8"), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Dns, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Dns.QueryName" && d.Value == "example.com");
        Assert.Contains(packet.Details, d => d.Name == "Dns.QueryType" && d.Value == "A");
    }

    internal static byte[] BuildDnsQuery(string name, ushort qtype)
    {
        var msg = new List<byte> { 0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
        foreach (var label in name.Split('.'))
        {
            msg.Add((byte)label.Length);
            msg.AddRange(Encoding.ASCII.GetBytes(label));
        }
        msg.Add(0);
        msg.Add((byte)(qtype >> 8)); msg.Add((byte)qtype);
        msg.Add(0); msg.Add(1);
        return [.. msg];
    }

    [Fact]
    public void Decode_IPv6Tcp_Works()
    {
        var packetBytes = new List<byte>();
        var tcp = Tcp(40000, 22, 0x02);
        packetBytes.Add(0x60); packetBytes.Add(0); packetBytes.Add(0); packetBytes.Add(0);
        packetBytes.Add((byte)(tcp.Length >> 8)); packetBytes.Add((byte)tcp.Length);
        packetBytes.Add(6); // next header TCP
        packetBytes.Add(128); // hop limit
        packetBytes.AddRange(IPAddress.Parse("fe80::1").GetAddressBytes().Length == 16
            ? IPAddress.Parse("2001:db8::1").GetAddressBytes()
            : IPAddress.Parse("2001:db8::1").GetAddressBytes());
        packetBytes.AddRange(IPAddress.Parse("2001:db8::2").GetAddressBytes());
        packetBytes.AddRange(tcp);
        var frame = Ethernet([.. packetBytes], 0x86DD);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, _ => false);
        Assert.NotNull(packet);
        Assert.Equal("2001:db8::1", packet.SourceAddress);
        Assert.Equal("2001:db8::2", packet.DestinationAddress);
        Assert.Equal(TrafficProtocol.Ssh, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Ip.HopLimit" && d.Value == "128");
    }

    [Fact]
    public void Decode_RawIpFrame_Works()
    {
        var ip = IPv4(6, Tcp(1234, 80, 0x18, Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: example.org\r\n\r\n")));
        var packet = PacketDecoder.Decode(ip, LinkFrameKind.RawIp, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Http, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Http.Method" && d.Value == "GET");
        Assert.Contains(packet.Details, d => d.Name == "Http.Host" && d.Value == "example.org");
    }

    [Fact]
    public void Decode_TlsClientHello_ExtractsSni()
    {
        var hello = BuildClientHello("example.com");
        var frame = Ethernet(IPv4(6, Tcp(51001, 443, 0x18, hello)), 0x0800);
        var packet = PacketDecoder.Decode(frame, LinkFrameKind.Ethernet, Ts, IsLocal);
        Assert.NotNull(packet);
        Assert.Equal(TrafficProtocol.Https, packet.Protocol);
        Assert.Contains(packet.Details, d => d.Name == "Tls.ServerName" && d.Value == "example.com");
    }

    internal static byte[] BuildClientHello(string host)
    {
        var hostBytes = Encoding.ASCII.GetBytes(host);
        // SNI extension data: list len(2), type(1)=0, name len(2), name
        var sniData = new List<byte>();
        var entryLen = 1 + 2 + hostBytes.Length;
        sniData.Add((byte)(entryLen >> 8)); sniData.Add((byte)entryLen);
        sniData.Add(0);
        sniData.Add((byte)(hostBytes.Length >> 8)); sniData.Add((byte)hostBytes.Length);
        sniData.AddRange(hostBytes);

        var extensions = new List<byte>();
        extensions.AddRange([0x00, 0x00]); // type server_name
        extensions.Add((byte)(sniData.Count >> 8)); extensions.Add((byte)sniData.Count);
        extensions.AddRange(sniData);

        var body = new List<byte>();
        body.AddRange([0x03, 0x03]); // version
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

    [Fact]
    public void Decode_Fuzz_NeverThrows()
    {
        var rng = new Random(42);
        for (var i = 0; i < 2000; i++)
        {
            var len = rng.Next(0, 120);
            var buf = new byte[len];
            rng.NextBytes(buf);
            var p1 = PacketDecoder.Decode(buf, LinkFrameKind.Ethernet, Ts, IsLocal);
            var p2 = PacketDecoder.Decode(buf, LinkFrameKind.RawIp, Ts, IsLocal);
            _ = p1; _ = p2;
        }
        // Truncations of a valid frame at every length.
        var valid = Ethernet(IPv4(6, Tcp(1, 443, 0x02)), 0x0800);
        for (var cut = 0; cut < valid.Length; cut++)
        {
            _ = PacketDecoder.Decode(valid.AsSpan(0, cut), LinkFrameKind.Ethernet, Ts, IsLocal);
        }
        Assert.Null(PacketDecoder.Decode(ReadOnlySpan<byte>.Empty, LinkFrameKind.Ethernet, Ts, IsLocal));
        Assert.Null(PacketDecoder.Decode(new byte[] { 0xFF, 0xFF }, LinkFrameKind.RawIp, Ts, IsLocal));
    }
}

public sealed class PacketRingBufferTests
{
    private static DecodedPacket Packet(int i) => new(
        DateTimeOffset.UtcNow, "1.1.1.1", "2.2.2.2", 1000 + i, 443, TrafficProtocol.Https, 100, true, [], null, null);

    [Fact]
    public void RingBuffer_CapsAndDropsOldest()
    {
        var buffer = new PacketRingBuffer(100);
        for (var i = 0; i < 250; i++) buffer.Add(Packet(i));
        Assert.Equal(100, buffer.Count);
        Assert.Equal(150, buffer.DroppedCount);
        var snapshot = buffer.Snapshot(10);
        Assert.Equal(10, snapshot.Count);
        Assert.Equal(249 + 1000, snapshot[0].SourcePort); // newest first
        Assert.Equal(240 + 1000, snapshot[9].SourcePort);
    }

    [Fact]
    public void RingBuffer_ConcurrentAdds_EndAtCapacity()
    {
        var buffer = new PacketRingBuffer(1000);
        Parallel.For(0, 50_000, i => buffer.Add(Packet(i)));
        Assert.Equal(1000, buffer.Count);
        Assert.Equal(49_000, buffer.DroppedCount);
        Assert.Equal(1000, buffer.Snapshot(1000).Count);
    }

    [Fact]
    public void RingBuffer_ClampsCapacity()
    {
        Assert.Equal(100, new PacketRingBuffer(1).Capacity);
        Assert.Equal(100_000, new PacketRingBuffer(999_999).Capacity);
    }
}

public sealed class ProcessAttributionMatcherTests
{
    private static DecodedPacket Packet(bool outbound, TrafficProtocol proto = TrafficProtocol.Https) => new(
        DateTimeOffset.UtcNow,
        outbound ? "192.168.1.10" : "8.8.8.8",
        outbound ? "8.8.8.8" : "192.168.1.10",
        outbound ? 51000 : 443,
        outbound ? 443 : 51000,
        proto, 100, outbound, [],
        IPAddress.Parse(outbound ? "192.168.1.10" : "8.8.8.8"),
        IPAddress.Parse(outbound ? "8.8.8.8" : "192.168.1.10"));

    private static ConnectionRow Tcp(int pid, string local = "192.168.1.10", int lport = 51000, string remote = "8.8.8.8", int rport = 443) =>
        new(true, IPAddress.Parse(local), lport, IPAddress.Parse(remote), rport, pid);

    [Fact]
    public void Match_TcpExactFourTuple()
    {
        var table = new ConnectionTableSnapshot([Tcp(111), Tcp(222, rport: 80)]);
        Assert.Equal(111, ProcessAttributionMatcher.Match(Packet(true), table));
    }

    [Fact]
    public void Match_TcpLocalOnlyFallback()
    {
        // Remote port differs (connection already closing / NAT rewrite): local endpoint still attributes.
        var table = new ConnectionTableSnapshot([Tcp(333, rport: 9999)]);
        Assert.Equal(333, ProcessAttributionMatcher.Match(Packet(true), table));
    }

    [Fact]
    public void Match_TcpInbound_UsesDestinationAsLocal()
    {
        var table = new ConnectionTableSnapshot([Tcp(444)]);
        Assert.Equal(444, ProcessAttributionMatcher.Match(Packet(false), table));
    }

    [Fact]
    public void Match_UdpOutboundAndInbound()
    {
        var udpRow = new ConnectionRow(false, IPAddress.Parse("192.168.1.10"), 51000, IPAddress.Any, 0, 555);
        var table = new ConnectionTableSnapshot([udpRow]);
        Assert.Equal(555, ProcessAttributionMatcher.Match(Packet(true, TrafficProtocol.Udp), table));
        Assert.Equal(555, ProcessAttributionMatcher.Match(Packet(false, TrafficProtocol.Udp), table));
    }

    [Fact]
    public void Match_NoMatch_ReturnsNull_ShortLivedConnectionMiss()
    {
        // A connection that opened and closed between two table polls never
        // appears in any snapshot: the matcher correctly returns null.
        var table = new ConnectionTableSnapshot([Tcp(999, lport: 12345)]);
        Assert.Null(ProcessAttributionMatcher.Match(Packet(true), table));
        Assert.Null(ProcessAttributionMatcher.Match(Packet(true), ConnectionTableSnapshot.Empty));
    }
}

public sealed class LocalGeoIpTests
{
    private static string? RealGeoIpDirectory()
    {
        var env = Environment.GetEnvironmentVariable("NDSP_GEOIP_DIR");
        foreach (var candidate in new[] { env, "/tmp/geoip-assets" })
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                File.Exists(Path.Combine(candidate, LocalGeoIpDatabase.CountryFileName)) &&
                File.Exists(Path.Combine(candidate, LocalGeoIpDatabase.AsnFileName)))
            {
                return candidate;
            }
        }
        return null;
    }

    [Fact]
    public void MapResults_MapsCountryAndAsnRecords()
    {
        var country = new Dictionary<string, object>
        {
            ["country"] = new Dictionary<string, object>
            {
                ["iso_code"] = "US",
                ["names"] = new Dictionary<string, object> { ["en"] = "United States" },
            },
        };
        var asn = new Dictionary<string, object>
        {
            ["autonomous_system_organization"] = "Google LLC",
            ["autonomous_system_number"] = 15169L,
        };
        var info = LocalGeoIpDatabase.MapResults(country, asn);
        Assert.NotNull(info);
        Assert.Equal("US", info.CountryCode);
        Assert.Equal("United States", info.CountryName);
        Assert.Equal("Google LLC", info.Organization);
        Assert.Equal(15169, info.AutonomousSystemNumber);
        Assert.Null(LocalGeoIpDatabase.MapResults(null, null));
        Assert.Null(LocalGeoIpDatabase.MapResults(new Dictionary<string, object>(), new Dictionary<string, object>()));
    }

    [Fact]
    public void Lookup_PrivateAddresses_ReturnNull_AndMissingFilesNeverThrow()
    {
        using var db = new LocalGeoIpDatabase(Path.Combine(Path.GetTempPath(), "no-such-geoip-dir-xyz"));
        Assert.False(db.IsAvailable);
        Assert.Null(db.Lookup(IPAddress.Parse("8.8.8.8")));
        Assert.True(LocalGeoIpDatabase.IsPrivateOrReserved(IPAddress.Parse("192.168.1.1")));
        Assert.True(LocalGeoIpDatabase.IsPrivateOrReserved(IPAddress.Parse("10.0.0.5")));
        Assert.True(LocalGeoIpDatabase.IsPrivateOrReserved(IPAddress.Loopback));
        Assert.True(LocalGeoIpDatabase.IsPrivateOrReserved(IPAddress.Parse("fe80::1")));
        Assert.False(LocalGeoIpDatabase.IsPrivateOrReserved(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public async Task Updater_FreshFiles_ReturnTrueWithoutNetwork()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "geoip-test-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, LocalGeoIpDatabase.CountryFileName), "stub");
            File.WriteAllText(Path.Combine(dir, LocalGeoIpDatabase.AsnFileName), "stub");
            var updater = new GeoIpDatabaseUpdater();
            Assert.True(await updater.EnsureDatabasesAsync(dir));
            Assert.Null(updater.LastError);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Updater_Cancelled_ReturnsFalseWithoutThrowing()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "geoip-test-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var updater = new GeoIpDatabaseUpdater();
            Assert.False(await updater.EnsureDatabasesAsync(dir, cts.Token));
            Assert.NotNull(updater.LastError);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LocalGeoIp_real_database_lookups_when_files_present()
    {
        var dir = RealGeoIpDirectory();
        if (dir is null) return; // CI / machines without the downloaded DB-IP files: no-op pass.
        using var db = new LocalGeoIpDatabase(dir);
        Assert.True(db.IsAvailable);
        var google = db.Lookup(IPAddress.Parse("8.8.8.8"));
        Assert.NotNull(google);
        Assert.Equal("US", google.CountryCode);
        Assert.Equal(15169, google.AutonomousSystemNumber);
        Assert.Contains("Google", google.Organization);
        var cloudflare = db.Lookup(IPAddress.Parse("1.1.1.1"));
        Assert.NotNull(cloudflare);
        Assert.Equal(13335, cloudflare.AutonomousSystemNumber);
        Assert.Contains("Cloudflare", cloudflare.Organization);
        Assert.Null(db.Lookup(IPAddress.Parse("192.168.1.1")));
    }
}

public sealed class TrafficAggregatorTests
{
    private static readonly DateTimeOffset Base = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static DecodedPacket Packet(DateTimeOffset ts, bool outbound, int len, TrafficProtocol proto, string remote = "8.8.8.8") => new(
        ts,
        outbound ? "192.168.1.10" : remote,
        outbound ? remote : "192.168.1.10",
        outbound ? 51000 : 443,
        outbound ? 443 : 51000,
        proto, len, outbound, [],
        IPAddress.Parse(outbound ? "192.168.1.10" : remote),
        IPAddress.Parse(outbound ? remote : "192.168.1.10"));

    [Fact]
    public void Aggregator_ThroughputBuckets_ZeroFilled()
    {
        var now = Base.AddSeconds(10);
        var agg = new TrafficAggregator(() => now);
        agg.Observe(Packet(Base.AddSeconds(9), true, 100, TrafficProtocol.Https), "chrome");
        agg.Observe(Packet(Base.AddSeconds(9), false, 300, TrafficProtocol.Https), "chrome");
        agg.Observe(Packet(Base.AddSeconds(10), true, 50, TrafficProtocol.Https), "chrome");

        var series = agg.ThroughputSeries(3);
        Assert.Equal(3, series.Count);
        Assert.Equal(0, series[0].InBytes + series[0].OutBytes); // zero-filled oldest bucket
        Assert.Equal(300, series[1].InBytes);
        Assert.Equal(100, series[1].OutBytes);
        Assert.Equal(50, series[2].OutBytes);
        Assert.True(series[0].Timestamp < series[1].Timestamp && series[1].Timestamp < series[2].Timestamp);
    }

    [Fact]
    public void Aggregator_ProcessProtocolAndDestinations()
    {
        var agg = new TrafficAggregator(() => Base);
        agg.Observe(Packet(Base, true, 1000, TrafficProtocol.Https), "chrome");
        agg.Observe(Packet(Base, false, 2000, TrafficProtocol.Https), "chrome");
        agg.Observe(Packet(Base, true, 500, TrafficProtocol.Dns, "1.1.1.1"), null);
        agg.Observe(Packet(Base, true, 100, TrafficProtocol.Dns, "1.1.1.1"), "svchost");

        var processes = agg.ProcessTraffic();
        Assert.Equal("chrome", processes[0].ProcessName);
        Assert.Equal(3000, processes[0].TotalBytes);
        Assert.Contains(processes, p => p.ProcessName == "Unknown" && p.TotalBytes == 500);

        var protocols = agg.ProtocolShare();
        Assert.Equal(TrafficProtocol.Https, protocols[0].Protocol);
        Assert.Equal(3000, protocols[0].Bytes);
        Assert.Equal(600, protocols[1].Bytes);

        var destinations = agg.TopDestinations(10);
        Assert.Equal("8.8.8.8", destinations[0].DestinationAddress);
        Assert.Equal(3000, destinations[0].Bytes);
        Assert.Equal("1.1.1.1", destinations[1].DestinationAddress);
        Assert.Equal(IPAddress.Parse("1.1.1.1"), destinations[1].Ip);
    }
}

public sealed class TrafficFloodTests
{
    [Fact]
    public void Flood_100kPackets_BufferAndAggregatorComplete()
    {
        var buffer = new PacketRingBuffer(10_000);
        var agg = new TrafficAggregator();
        var ts = DateTimeOffset.UtcNow;
        for (var i = 0; i < 100_000; i++)
        {
            var packet = new DecodedPacket(
                ts, "192.168.1.10", "8.8.8.8", 51000, 443, TrafficProtocol.Https, 1500, true, [],
                IPAddress.Parse("192.168.1.10"), IPAddress.Parse("8.8.8.8"));
            buffer.Add(packet);
            agg.Observe(packet, "flood");
        }
        Assert.Equal(10_000, buffer.Count);
        Assert.Equal(90_000, buffer.DroppedCount);
        var processes = agg.ProcessTraffic();
        Assert.Single(processes);
        Assert.Equal(100_000, processes[0].Packets);
        Assert.Equal(150_000_000, processes[0].TotalBytes);
    }
}
