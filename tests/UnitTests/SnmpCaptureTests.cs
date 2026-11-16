using System.Buffers.Binary;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.0.0 — SNMP mapping tests. All inputs are synthetic OID → string varbind
/// dictionaries in exactly the shape <see cref="SnmpMonitorService"/> produces
/// from SharpSnmpLib variables; no live agent is contacted.
/// </summary>
public class SnmpMappingTests
{
    private static Dictionary<string, string> Varbinds(params (string Oid, string Value)[] entries)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (oid, value) in entries) dict[oid] = value;
        return dict;
    }

    [Fact]
    public void MapInterfaces_AssemblesRowsByIndex()
    {
        var varbinds = Varbinds(
            ("1.3.6.1.2.1.2.2.1.2.1", "eth0"),
            ("1.3.6.1.2.1.2.2.1.8.1", "1"),
            ("1.3.6.1.2.1.2.2.1.10.1", "123456"),
            ("1.3.6.1.2.1.2.2.1.16.1", "654321"),
            ("1.3.6.1.2.1.2.2.1.2.2", "wlan0"),
            ("1.3.6.1.2.1.2.2.1.8.2", "2"),
            ("1.3.6.1.2.1.2.2.1.10.2", "0"),
            ("1.3.6.1.2.1.2.2.1.16.2", "42"));

        var interfaces = SnmpMapping.MapInterfaces(varbinds);

        Assert.Equal(2, interfaces.Count);
        Assert.Equal(new SnmpInterface(1, "eth0", "up", 123456UL, 654321UL), interfaces[0]);
        Assert.Equal(new SnmpInterface(2, "wlan0", "down", 0UL, 42UL), interfaces[1]);
    }

    [Fact]
    public void MapInterfaces_OrdersByIndexAndFillsDefaults()
    {
        // Index 10 arrives before index 2; index 2 has no ifDescr; index 10 has
        // only a status. Rows must come out in index order with sane defaults.
        var varbinds = Varbinds(
            ("1.3.6.1.2.1.2.2.1.8.10", "5"),
            ("1.3.6.1.2.1.2.2.1.10.2", "777"));

        var interfaces = SnmpMapping.MapInterfaces(varbinds);

        Assert.Equal(2, interfaces.Count);
        Assert.Equal(new SnmpInterface(2, "if2", "unknown", 777UL, 0UL), interfaces[0]);
        Assert.Equal(new SnmpInterface(10, "if10", "dormant", 0UL, 0UL), interfaces[1]);
    }

    [Fact]
    public void MapInterfaces_IgnoresUnrelatedAndMalformedOids()
    {
        var varbinds = Varbinds(
            ("1.3.6.1.2.1.1.5.0", "router"),                    // sysName — not an interface column
            ("1.3.6.1.2.1.2.2.1.2", "no-index"),                // bare column OID
            ("1.3.6.1.2.1.2.2.1.2.x", "bad-index"),
            ("1.3.6.1.2.1.2.2.1.20.1", "some-other-column"),    // ifXTable-ish, not requested
            ("1.3.6.1.2.1.2.2.1.10.3", "not-a-number"));

        var interfaces = SnmpMapping.MapInterfaces(varbinds);

        // Only the malformed-counter row survives, with the counter defaulted to 0.
        var row = Assert.Single(interfaces);
        Assert.Equal(new SnmpInterface(3, "if3", "unknown", 0UL, 0UL), row);
    }

    [Fact]
    public void MapInterfaces_DoesNotConfuseColumn10WithColumn1()
    {
        // ifInOctets is column .10; an OID under column .1 must not be read as it.
        var varbinds = Varbinds(("1.3.6.1.2.1.2.2.1.1.9", "9"));
        Assert.Empty(SnmpMapping.MapInterfaces(varbinds));
    }

    [Theory]
    [InlineData("1", "up")]
    [InlineData("2", "down")]
    [InlineData("3", "testing")]
    [InlineData("4", "unknown")]
    [InlineData("5", "dormant")]
    [InlineData("6", "notPresent")]
    [InlineData("7", "lowerLayerDown")]
    [InlineData("99", "99")]
    [InlineData(null, "unknown")]
    [InlineData("", "unknown")]
    public void MapOperStatus_MapsKnownValues(string? raw, string expected) =>
        Assert.Equal(expected, SnmpMapping.MapOperStatus(raw));

    [Fact]
    public void Uptime_FromTicks_ConvertsHundredthsOfASecond()
    {
        Assert.Equal(TimeSpan.Zero, SnmpMapping.UptimeFromTicks(0));
        Assert.Equal(TimeSpan.FromSeconds(1), SnmpMapping.UptimeFromTicks(100));
        // 2 days, 3 hours, 4 minutes, 5 seconds = 183,845 s = 18,384,500 ticks.
        Assert.Equal(new TimeSpan(2, 3, 4, 5), SnmpMapping.UptimeFromTicks(18_384_500));
    }

    [Fact]
    public void GetUptime_AndSysName_ReadSystemGroup()
    {
        var varbinds = Varbinds(
            (SnmpMapping.SysUpTimeOid, "18384500"),
            (SnmpMapping.SysNameOid, "core-router-1"));
        Assert.Equal(new TimeSpan(2, 3, 4, 5), SnmpMapping.GetUptime(varbinds));
        Assert.Equal("core-router-1", SnmpMapping.GetSysName(varbinds));

        Assert.Null(SnmpMapping.GetUptime(Varbinds((SnmpMapping.SysUpTimeOid, "garbage"))));
        Assert.Null(SnmpMapping.GetUptime(Varbinds()));
        Assert.Null(SnmpMapping.GetSysName(Varbinds((SnmpMapping.SysNameOid, "  "))));
    }

    [Theory]
    [InlineData(0u, "00:00:00")]
    [InlineData(100u, "00:00:01")]
    [InlineData(372_300u, "01:02:03")]           // 1 h 2 m 3 s
    [InlineData(18_384_500u, "2d 03:04:05")]     // 2 d 3 h 4 m 5 s
    [InlineData(3_600_000u, "10:00:00")]         // exactly 10 hours, no day component
    public void FormatUptime_FormatsTicks(uint ticks, string expected) =>
        Assert.Equal(expected, SnmpMapping.FormatUptime(ticks));

    [Fact]
    public void FormatUptime_ClampsNegativeSpans() =>
        Assert.Equal("00:00:00", SnmpMapping.FormatUptime(TimeSpan.FromSeconds(-5)));

    [Fact]
    public void TrySplitColumn_RequiresDotBoundaryAndSingleIndex()
    {
        Assert.True(SnmpMapping.TrySplitColumn("1.3.6.1.2.1.2.2.1.10.7", SnmpMapping.IfInOctetsPrefix, out var index));
        Assert.Equal(7, index);
        Assert.False(SnmpMapping.TrySplitColumn("1.3.6.1.2.1.2.2.1.10", SnmpMapping.IfInOctetsPrefix, out _));
        Assert.False(SnmpMapping.TrySplitColumn("1.3.6.1.2.1.2.2.1.10.1.2", SnmpMapping.IfInOctetsPrefix, out _));
        Assert.False(SnmpMapping.TrySplitColumn("1.3.6.1.2.1.2.2.1.2.1", SnmpMapping.IfInOctetsPrefix, out _));
    }
}

/// <summary>
/// v2.0.0 — SNMP service behaviour that needs no live agent: bad configuration
/// must come back as Reachable=false + Error, never as an exception, and the
/// batch poll must isolate faults per device.
/// </summary>
public class SnmpMonitorServiceTests
{
    [Fact]
    public async Task PollAsync_BlankHost_ReturnsUnreachableWithError()
    {
        var svc = new SnmpMonitorService();
        var status = await svc.PollAsync(new SnmpDevice { Name = "blank", Host = "  " });
        Assert.False(status.Reachable);
        Assert.NotNull(status.Error);
        Assert.Equal("blank", status.Name);
        Assert.Empty(status.Interfaces);
        Assert.Null(status.SysName);
        Assert.Null(status.Uptime);
    }

    [Fact]
    public async Task PollAsync_UnresolvableHost_ReturnsUnreachableWithError()
    {
        var svc = new SnmpMonitorService(TimeSpan.FromSeconds(1));
        var status = await svc.PollAsync(new SnmpDevice
        {
            Name = "ghost",
            Host = "no-such-host.invalid",
            Port = 161,
            Community = "public",
        });
        Assert.False(status.Reachable);
        Assert.NotNull(status.Error);
    }

    [Fact]
    public async Task PollAllAsync_IsolatesFaultsAndKeepsOrder()
    {
        var svc = new SnmpMonitorService(TimeSpan.FromSeconds(1));
        var results = await svc.PollAllAsync(
        [
            new SnmpDevice { Name = "a", Host = "" },
            new SnmpDevice { Name = "b", Host = "no-such-host.invalid" },
        ]);
        Assert.Equal(2, results.Count);
        Assert.Equal("a", results[0].Name);
        Assert.Equal("b", results[1].Name);
        Assert.All(results, r => Assert.False(r.Reachable));
        Assert.All(results, r => Assert.NotNull(r.Error));
    }

    [Fact]
    public async Task PollAllAsync_EmptyInput_ReturnsEmpty()
    {
        var svc = new SnmpMonitorService();
        Assert.Empty(await svc.PollAllAsync([]));
    }

    [Fact]
    public void Timeout_DefaultsToThreeSecondsAndClamps()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), new SnmpMonitorService().Timeout);
        Assert.Equal(TimeSpan.FromMilliseconds(250), new SnmpMonitorService(TimeSpan.FromMilliseconds(1)).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(60), new SnmpMonitorService(TimeSpan.FromHours(1)).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), new SnmpMonitorService(TimeSpan.FromSeconds(5)).Timeout);
    }
}

/// <summary>
/// v2.0.0 — PCAP writer byte layout: global header fields and per-packet
/// records are asserted byte-for-byte against the libpcap format.
/// </summary>
public class PcapWriterTests
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).AddMicroseconds(123_456);

    [Fact]
    public void GlobalHeader_HasMagicVersionSnapLenAndLinkType()
    {
        var header = PcapWriter.BuildGlobalHeader(PcapWriter.LinkTypeRaw, 65535);
        Assert.Equal(24, header.Length);
        // Little-endian file: magic 0xa1b2c3d4 is stored as d4 c3 b2 a1.
        Assert.Equal(new byte[] { 0xd4, 0xc3, 0xb2, 0xa1 }, header[0..4]);
        Assert.Equal(0xa1b2c3d4u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4, 2))); // version major
        Assert.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6, 2))); // version minor
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4)));           // thiszone
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4)));        // sigfigs
        Assert.Equal(65535u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16, 4)));    // snaplen
        Assert.Equal(101u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20, 4)));      // LINKTYPE_RAW
    }

    [Fact]
    public void GlobalHeader_EthernetLinkTypeIsOne()
    {
        var header = PcapWriter.BuildGlobalHeader(PcapWriter.LinkTypeEthernet);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20, 4)));
    }

    [Fact]
    public void WritePacket_RecordHeaderAndPayloadAreExact()
    {
        using var ms = new MemoryStream();
        using (var writer = new PcapWriter(ms, PcapWriter.LinkTypeRaw, leaveOpen: true))
        {
            var payload = new byte[] { 0x45, 0x00, 0x00, 0x1c, 0xde, 0xad };
            writer.WritePacket(payload, Stamp);
            Assert.Equal(1, writer.PacketsWritten);
            Assert.Equal(24 + 16 + payload.Length, writer.BytesWritten);
        }

        var bytes = ms.ToArray();
        Assert.Equal(24 + 16 + 6, bytes.Length);
        var record = bytes.AsSpan(24, 16);
        Assert.Equal(1_700_000_000u, BinaryPrimitives.ReadUInt32LittleEndian(record[0..4]));  // ts_sec
        Assert.Equal(123_456u, BinaryPrimitives.ReadUInt32LittleEndian(record[4..8]));        // ts_usec
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(record[8..12]));             // incl_len
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(record[12..16]));            // orig_len
        Assert.Equal(new byte[] { 0x45, 0x00, 0x00, 0x1c, 0xde, 0xad }, bytes[40..]);
    }

    [Fact]
    public void WritePacket_TruncatesToSnapLenButKeepsOrigLen()
    {
        using var ms = new MemoryStream();
        using (var writer = new PcapWriter(ms, PcapWriter.LinkTypeRaw, snapLen: 4, leaveOpen: true))
        {
            writer.WritePacket(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Stamp);
            Assert.Equal(24 + 16 + 4, writer.BytesWritten);
        }

        var bytes = ms.ToArray();
        Assert.Equal(24 + 16 + 4, bytes.Length);
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24 + 8, 4)));   // incl_len
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24 + 12, 4)));  // orig_len
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, bytes[40..]);
    }

    [Fact]
    public void WritePacket_ExplicitOriginalLengthIsHonoured()
    {
        using var ms = new MemoryStream();
        using (var writer = new PcapWriter(ms, PcapWriter.LinkTypeEthernet, leaveOpen: true))
        {
            writer.WritePacket(new byte[] { 9, 9 }, Stamp, originalLength: 1500);
        }
        var bytes = ms.ToArray();
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24 + 8, 4)));
        Assert.Equal(1500u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24 + 12, 4)));
    }

    [Fact]
    public void MultiplePackets_AppendSequentially()
    {
        using var ms = new MemoryStream();
        using (var writer = new PcapWriter(ms, leaveOpen: true))
        {
            writer.WritePacket(new byte[] { 1 }, Stamp);
            writer.WritePacket(new byte[] { 2, 2 }, Stamp.AddSeconds(1));
            Assert.Equal(2, writer.PacketsWritten);
            Assert.Equal(24 + (16 + 1) + (16 + 2), writer.BytesWritten);
        }
        var bytes = ms.ToArray();
        Assert.Equal(24 + 17 + 18, bytes.Length);
        Assert.Equal((byte)1, bytes[40]);
        Assert.Equal((byte)2, bytes[24 + 17 + 16]);
        Assert.Equal(1_700_000_001u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24 + 17, 4)));
    }
}

/// <summary>
/// v2.0.0 — packet capture argument clamping and graceful failure. No live
/// capture is attempted: with an interface that matches nothing, CaptureAsync
/// must report an error result instead of throwing, on any OS.
/// </summary>
public class PacketCaptureServiceTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-50, 1)]
    [InlineData(1, 1)]
    [InlineData(42, 42)]
    [InlineData(300, 300)]
    [InlineData(301, 300)]
    [InlineData(int.MaxValue, 300)]
    public void ClampSeconds_ClampsTo1To300(int input, int expected) =>
        Assert.Equal(expected, PacketCaptureService.ClampSeconds(input));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 1)]
    [InlineData(999, 999)]
    [InlineData(100_000, 100_000)]
    [InlineData(100_001, 100_000)]
    [InlineData(int.MaxValue, 100_000)]
    public void ClampPackets_ClampsTo1To100000(int input, int expected) =>
        Assert.Equal(expected, PacketCaptureService.ClampPackets(input));

    [Fact]
    public async Task CaptureAsync_UnknownInterface_ReturnsErrorResultNeverThrows()
    {
        var svc = new PacketCaptureService();
        var path = Path.Combine(Path.GetTempPath(), $"ndsp-test-{Guid.NewGuid():N}.pcap");
        try
        {
            var result = await svc.CaptureAsync("no-such-interface-xyz", 1, 1, path);
            Assert.Equal(path, result.FilePath);
            Assert.NotNull(result.Error);
            Assert.Contains(result.BackendUsed,
                new[] { PacketCaptureService.BackendNone, PacketCaptureService.BackendSharpPcap, PacketCaptureService.BackendRawSocket });
            if (result.BackendUsed == PacketCaptureService.BackendNone)
                Assert.Equal(0, result.PacketsWritten);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
