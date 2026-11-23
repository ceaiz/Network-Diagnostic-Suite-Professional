using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v1.2.0 — star topology and update-check parsing tests.</summary>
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
        Assert.Contains(graph.Nodes, n => n.Label.StartsWith("Phone", StringComparison.Ordinal));
    }
}

