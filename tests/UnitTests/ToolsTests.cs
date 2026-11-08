using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v1.2.0 — subnet calculator, star topology, update-check parsing, Wi-Fi bands.</summary>
public class SubnetCalculatorTests
{
    [Theory]
    [InlineData("192.168.1.10/24", "192.168.1.0", "192.168.1.255", "192.168.1.1", "192.168.1.254", 254U)]
    [InlineData("10.0.0.5/8", "10.0.0.0", "10.255.255.255", "10.0.0.1", "10.255.255.254", 16777214U)]
    [InlineData("172.16.4.9/30", "172.16.4.8", "172.16.4.11", "172.16.4.9", "172.16.4.10", 2U)]
    public void Compute_KnownCidrs_ProduceExpectedRanges(string input, string net, string broadcast,
        string first, string last, uint usable)
    {
        var (valid, _, info) = SubnetCalculator.Compute(input);
        Assert.True(valid);
        Assert.Equal(net, info!.Network);
        Assert.Equal(broadcast, info.Broadcast);
        Assert.Equal(first, info.FirstHost);
        Assert.Equal(last, info.LastHost);
        Assert.Equal(usable, info.UsableHosts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an ip")]
    [InlineData("300.1.1.1/24")]
    [InlineData("1.2.3.4/33")]
    public void Compute_RejectsInvalidInput(string? input)
    {
        var (valid, _, _) = SubnetCalculator.Compute(input);
        Assert.False(valid);
    }

    [Fact]
    public void Compute_MarksPrivateRanges()
    {
        var (_, _, info) = SubnetCalculator.Compute("192.168.1.0/24");
        Assert.True(info!.IsPrivate);
        var (_, _, publicInfo) = SubnetCalculator.Compute("8.8.8.0/24");
        Assert.False(publicInfo!.IsPrivate);
    }
}

public class TopologyServiceTests
{
    private static NetworkInventory Inventory(string? gateway) => new(
        [new AdapterInfoModel("Ethernet", "desc", "Ethernet", "Up", "AA:BB:CC:DD:EE:FF",
            ["192.168.1.10"], [], gateway is null ? [] : [gateway], ["192.168.1.1"], ["255.255.255.0"], 100, 200, 1500)],
        [], [], null, gateway, null, null, true, null, DateTimeOffset.UtcNow);

    private static LanHost Host(string ip, bool responded, string? hostname = null) =>
        new(ip, hostname, "AA:BB:CC:00:00:01", null, responded, responded ? 1.5 : null);

    [Fact]
    public async Task BuildAsync_DevicesHangOffGateway_NotFromLocal()
    {
        var svc = new TopologyService();
        var graph = await svc.BuildAsync(Inventory("192.168.1.1"),
            [Host("192.168.1.1", true), Host("192.168.1.20", true, "laptop"), Host("192.168.1.21", true, "phone")]);
        Assert.Equal(4, graph.Nodes.Count); // local + gateway + 2 devices
        var edge = Assert.Single(graph.Edges, e => e.ToId == "lan_192.168.1.20");
        Assert.Equal("gateway", edge.FromId); // star topology: devices connect through the gateway
        Assert.True(edge.Verified);
    }

    [Fact]
    public async Task BuildAsync_MissingGateway_StillDrawsPlaceholder()
    {
        var svc = new TopologyService();
        var graph = await svc.BuildAsync(Inventory(null), [Host("192.168.1.20", true)]);
        Assert.Contains(graph.Nodes, n => n.Id == "gateway" && !n.Reachable);
    }

    [Fact]
    public async Task BuildAsync_ClassifiesDevicesFromHostnameClues()
    {
        var svc = new TopologyService();
        var graph = await svc.BuildAsync(Inventory("192.168.1.1"), [Host("192.168.1.20", true, "amir-iphone")]);
        Assert.Contains(graph.Nodes, n => n.Label.StartsWith("Phone"));
    }
}

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("V2.10.1", "2.10.1")]
    [InlineData("1.3.0-beta", "1.3.0")]
    public void ParseVersion_StripsDecorations(string tag, string expected) =>
        Assert.Equal(new Version(expected), UpdateChecker.ParseVersion(tag));

    [Fact]
    public void ParseVersion_Garbage_FallsBackToZero() =>
        Assert.Equal(new Version(0, 0, 0), UpdateChecker.ParseVersion("not-a-version"));
}

public class WiFiBandTests
{
    [Theory]
    [InlineData(6, "2.4 GHz")]
    [InlineData(11, "2.4 GHz")]
    [InlineData(36, "5 GHz")]
    [InlineData(149, "5 GHz")]
    public void BandOf_MapsChannelsCorrectly(int channel, string expected) =>
        Assert.Equal(expected, WiFiAnalyzerService.BandOf(channel));
}
