using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v2.1.0 live topology: radial layout (gateway centred, devices on
/// a ring around it) and per-node health bands from measured latency.</summary>
public sealed class TopologyV21Tests
{
    private static NetworkInventory Inventory(string? gateway) => new(
        [new AdapterInfoModel("Ethernet", "desc", "Ethernet", "Up", "AA:BB:CC:DD:EE:FF",
            ["192.168.1.10"], [], gateway is null ? [] : [gateway], ["192.168.1.1"], ["255.255.255.0"], 100, 200, 1500)],
        [], [], null, gateway, null, null, true, null, DateTimeOffset.UtcNow);

    private static LanHost Host(string ip, bool responded, double? latencyMs = 1.5) =>
        new(ip, null, "AA:BB:CC:00:00:01", null, responded, responded ? latencyMs : null);

    [Fact]
    public async Task Gateway_sits_in_the_centre_and_devices_ring_around_it()
    {
        var svc = new TopologyService();
        var graph = await svc.BuildAsync(Inventory("192.168.1.1"),
            [Host("192.168.1.1", true), Host("192.168.1.20", true), Host("192.168.1.21", true),
             Host("192.168.1.22", true), Host("192.168.1.23", true)]);

        var gateway = graph.Nodes.Single(n => n.Id == "gateway");
        Assert.Equal(0.5, gateway.X, 3);
        Assert.Equal(0.5, gateway.Y, 3);

        var devices = graph.Nodes.Where(n => n.Kind == "LanDevice").ToList();
        Assert.Equal(4, devices.Count);
        foreach (var device in devices)
        {
            var distance = Math.Sqrt(Math.Pow(device.X - 0.5, 2) + Math.Pow(device.Y - 0.5, 2));
            Assert.InRange(distance, 0.30, 0.45); // on the ring, not at the centre
        }
        // Ring positions are distinct.
        Assert.Equal(4, devices.Select(d => (Math.Round(d.X, 3), Math.Round(d.Y, 3))).Distinct().Count());
    }

    [Fact]
    public async Task Nodes_carry_health_bands_from_latency()
    {
        var svc = new TopologyService();
        var graph = await svc.BuildAsync(Inventory("192.168.1.1"),
            [Host("192.168.1.1", true, 5), Host("192.168.1.20", true, 200), Host("192.168.1.21", true, 900)]);
        Assert.Equal(TopologyNodeHealth.Ok, graph.Nodes.Single(n => n.Id == "gateway").Health);
        Assert.Equal(TopologyNodeHealth.Warning, graph.Nodes.Single(n => n.IpAddress == "192.168.1.20").Health);
        Assert.Equal(TopologyNodeHealth.Critical, graph.Nodes.Single(n => n.IpAddress == "192.168.1.21").Health);
    }
}
