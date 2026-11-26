using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.7.1: adversarial coverage for the attribution path that runs,
/// unguarded before the hotfix, on every captured packet. These are the
/// packet/table shapes real Windows traffic produces but synthetic test
/// data did not: IPv6 endpoints, port-less protocols, packets with no
/// parsed IPs, wildcard listeners, and owner rows with edge values.
/// ResolveAttribution must classify every one of them — never throw.
/// (A throw here is what could fault the capture loop; the loop is now
/// also guarded by PacketIngestGuard, defence in depth.)
/// </summary>
public sealed class AttributionAdversarialTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static ProcessAttributionService Service() =>
        new(ownerCacheTtl: TimeSpan.FromSeconds(30), clock: () => T0,
            processStartTimeProvider: _ => null, processNameResolver: _ => null);

    private static DecodedPacket Packet(string src, string dst, int? sport, int? dport,
        TrafficProtocol protocol = TrafficProtocol.Tcp) =>
        new(T0, src, dst, sport, dport, protocol, 100, true, [],
            IPAddress.TryParse(src, out var s) ? s : null,
            IPAddress.TryParse(dst, out var d) ? d : null);

    [Fact]
    public void Ipv6Packet_WithIpv6OwnerRow_Classifies()
    {
        var svc = Service();
        svc.SetSnapshot(new ConnectionTableSnapshot(
        [
            new ConnectionRow(true, IPAddress.Parse("fe80::1"), 51000, IPAddress.Parse("2606:4700:4700::1111"), 443, 4321)
        ]));
        var result = svc.ResolveAttribution(Packet("fe80::1", "2606:4700:4700::1111", 51000, 443));
        Assert.Equal(AttributionKind.Attributed, result.Kind);
        Assert.Equal(4321, result.ProcessId);
    }

    [Fact]
    public void PortLessProtocol_Icmp_ClassifiesWithoutThrowing()
    {
        var svc = Service();
        svc.SetSnapshot(new ConnectionTableSnapshot(
        [
            new ConnectionRow(true, IPAddress.Parse("192.168.1.10"), 0, IPAddress.Parse("8.8.8.8"), 0, 4)
        ]));
        var result = svc.ResolveAttribution(Packet("192.168.1.10", "8.8.8.8", null, null, TrafficProtocol.Icmp));
        Assert.True(Enum.IsDefined(result.Kind));
    }

    [Fact]
    public void PacketWithoutParsedIps_ClassifiesWithoutThrowing()
    {
        var svc = Service();
        svc.SetSnapshot(ConnectionTableSnapshot.Empty);
        var packet = new DecodedPacket(T0, "02-00-00-00-00-01", "ff-ff-ff-ff-ff-ff",
            null, null, TrafficProtocol.Other, 60, true, [], null, null);
        var result = svc.ResolveAttribution(packet);
        Assert.True(Enum.IsDefined(result.Kind));
    }

    [Fact]
    public void WildcardAndEdgeRows_DoNotThrow()
    {
        var svc = Service();
        svc.SetSnapshot(new ConnectionTableSnapshot(
        [
            new ConnectionRow(false, IPAddress.Any, 53, IPAddress.Any, 0, 0),
            new ConnectionRow(false, IPAddress.IPv6Any, 5353, IPAddress.IPv6Any, 0, 4),
            new ConnectionRow(true, IPAddress.Any, 0, IPAddress.Any, 0, int.MaxValue)
        ]));
        var udp = svc.ResolveAttribution(Packet("192.168.1.10", "8.8.8.8", 51000, 53, TrafficProtocol.Udp));
        Assert.True(Enum.IsDefined(udp.Kind));
        var tcp = svc.ResolveAttribution(Packet("192.168.1.10", "8.8.8.8", 51000, 443));
        Assert.True(Enum.IsDefined(tcp.Kind));
    }

    [Fact]
    public void Matcher_WithEmptyAndNullishTables_ReturnsNull_NotThrow()
    {
        var packet = Packet("192.168.1.10", "8.8.8.8", 51000, 443);
        Assert.Null(ProcessAttributionMatcher.Match(packet, ConnectionTableSnapshot.Empty));
        var noIps = new DecodedPacket(T0, "a", "b", null, null, TrafficProtocol.Other, 1, true, [], null, null);
        Assert.Null(ProcessAttributionMatcher.Match(noIps, ConnectionTableSnapshot.Empty));
    }
}
