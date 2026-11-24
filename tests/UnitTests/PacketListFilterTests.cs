using System.Net;
using NetworkDiagnostic.Network;
using Xunit;

namespace NetworkDiagnostic.Tests;

/// <summary>
/// v2.5.0 Phase 2: the Traffic Inspector's packet-list filter predicate —
/// process, protocol and source/destination text criteria, each optional.
/// </summary>
public sealed class PacketListFilterTests
{
    private static DecodedPacket Packet(
        TrafficProtocol protocol = TrafficProtocol.Https,
        string source = "192.168.1.10", string destination = "93.184.216.34") =>
        new(DateTimeOffset.UnixEpoch, source, destination, 51000, 443, protocol, 60,
            IsOutbound: true, [], IPAddress.Parse(source), IPAddress.Parse(destination));

    [Fact]
    public void NoCriteria_MatchesEverything()
    {
        Assert.True(PacketListFilter.Matches(Packet(), null, null, null, null));
        Assert.True(PacketListFilter.Matches(Packet(), "chrome", null, null, null));
        Assert.False(PacketListFilter.AnyActive(null, null, null));
        Assert.False(PacketListFilter.AnyActive(null, "  ", ""));
    }

    [Fact]
    public void ProtocolCriterion_FiltersByProtocol()
    {
        Assert.True(PacketListFilter.Matches(Packet(TrafficProtocol.Dns), null, TrafficProtocol.Dns, null, null));
        Assert.False(PacketListFilter.Matches(Packet(TrafficProtocol.Https), null, TrafficProtocol.Dns, null, null));
        Assert.True(PacketListFilter.AnyActive(TrafficProtocol.Dns, null, null));
    }

    [Fact]
    public void ProcessCriterion_IsCaseInsensitiveExact_AndRequiresAttribution()
    {
        Assert.True(PacketListFilter.Matches(Packet(), "Chrome", null, "chrome", null));
        Assert.False(PacketListFilter.Matches(Packet(), "firefox", null, "chrome", null));
        Assert.False(PacketListFilter.Matches(Packet(), null, null, "chrome", null));
        Assert.False(PacketListFilter.Matches(Packet(), "chromedriver", null, "chrome", null));
    }

    [Fact]
    public void AddressCriterion_MatchesSourceOrDestinationSubstring()
    {
        Assert.True(PacketListFilter.Matches(Packet(), null, null, null, "192.168"));
        Assert.True(PacketListFilter.Matches(Packet(), null, null, null, "216.34"));
        Assert.True(PacketListFilter.Matches(Packet(), null, null, null, "93.184.216.34"));
        Assert.False(PacketListFilter.Matches(Packet(), null, null, null, "10.0.0"));
    }

    [Fact]
    public void AllCriteria_MustAllPass()
    {
        var packet = Packet(TrafficProtocol.Https);
        Assert.True(PacketListFilter.Matches(packet, "chrome", TrafficProtocol.Https, "chrome", "93.184"));
        Assert.False(PacketListFilter.Matches(packet, "chrome", TrafficProtocol.Dns, "chrome", "93.184"));
        Assert.False(PacketListFilter.Matches(packet, "chrome", TrafficProtocol.Https, "firefox", "93.184"));
        Assert.False(PacketListFilter.Matches(packet, "chrome", TrafficProtocol.Https, "chrome", "8.8.8.8"));
    }
}
