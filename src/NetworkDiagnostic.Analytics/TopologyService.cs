using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>
/// Builds a topology graph that mirrors how a real LAN is wired: an inferred upstream link to
/// the Internet, the default gateway as the hub, the local machine attached to it through the
/// adapter that actually owns the default route, and LAN devices hanging off the gateway's
/// L2 segment. ICMP-verified relationships are drawn solid; everything inferred is dashed.
/// Devices that only appear in the ARP table (ICMP blocked) are included as unverified nodes.
/// </summary>
public sealed class TopologyService : ITopologyService
{
    public Task<TopologyGraph> BuildAsync(NetworkInventory inventory, IReadOnlyList<LanHost> lanHosts, CancellationToken ct = default)
    {
        var nodes = new List<TopologyNode>();
        var edges = new List<TopologyEdge>();

        var gateway = inventory.DefaultGateway;
        // The primary adapter is the one whose gateway matches the routing table's default
        // gateway — picking "first Up adapter" used to draw the graph around a virtual or
        // VPN adapter and made the whole topology wrong on multi-adapter machines.
        var local = PickPrimaryAdapter(inventory, gateway);
        var localIp = local?.IPv4.FirstOrDefault() ?? "unknown";
        nodes.Add(new TopologyNode("local", Environment.MachineName, localIp, local?.MacAddress, "Local", true, null, 0.5, 0.34));

        // Inferred upstream: the WAN side of the gateway.
        nodes.Add(new TopologyNode("internet", "Internet", "upstream", null, "Internet", false, null, 0.5, 0.06));

        var gatewayReachable = false;
        if (!string.IsNullOrEmpty(gateway))
        {
            var gatewayHost = lanHosts.FirstOrDefault(h => h.Address == gateway);
            // The gateway is considered verified when it answered ICMP or when the ARP table
            // carries its MAC — routers frequently rate-limit echo replies.
            gatewayReachable = gatewayHost?.Responded ?? false
                || inventory.Neighbors.Any(n => string.Equals(n.Address, gateway, StringComparison.OrdinalIgnoreCase) && n.MacAddress is not null);
            nodes.Add(new TopologyNode("gateway", "Default gateway", gateway, gatewayHost?.MacAddress, "Gateway", gatewayReachable,
                gatewayHost?.LatencyMs, 0.5, 0.62));
            edges.Add(new TopologyEdge("local", "gateway", "default route (verified)", gatewayReachable));
            edges.Add(new TopologyEdge("gateway", "internet", "upstream (inferred)", false));
        }

        var devices = lanHosts
            .Where(h => h.Address != gateway && Network.LanDiscoveryService.IsRoutableUnicast(h.Address))
            .OrderBy(h => h.Responded ? 0 : 1)
            .Take(60)
            .ToList();
        var count = devices.Count;
        for (var i = 0; i < count; i++)
        {
            var host = devices[i];
            // Fan the devices out along the lower half of the canvas around the hub.
            var angle = count == 1 ? Math.PI / 2 : Math.PI * (0.08 + 0.84 * i / (count - 1));
            var x = 0.5 + 0.44 * Math.Cos(angle);
            var y = 0.82 + 0.17 * Math.Sin(angle);
            nodes.Add(new TopologyNode($"lan_{host.Address}", host.Hostname ?? host.Address, host.Address,
                host.MacAddress, "LanDevice", host.Responded, host.LatencyMs, x, y));
            // Devices share the gateway's L2 segment; only ICMP-verified reachability is solid.
            var hubId = gateway is null ? "local" : "gateway";
            var label = host.Responded ? "same subnet (ICMP verified)" : "L2 segment (ARP only, ICMP blocked)";
            edges.Add(new TopologyEdge(hubId, $"lan_{host.Address}", label, host.Responded));
        }

        return Task.FromResult(new TopologyGraph(nodes, edges, DateTimeOffset.UtcNow));
    }

    private static AdapterInfoModel? PickPrimaryAdapter(NetworkInventory inventory, string? gateway)
    {
        var up = inventory.Adapters.Where(a => a.Status == "Up" && a.IPv4.Count > 0).ToList();
        if (up.Count == 0) return null;
        if (!string.IsNullOrEmpty(gateway))
        {
            var owner = up.FirstOrDefault(a => a.Gateways.Contains(gateway, StringComparer.OrdinalIgnoreCase));
            if (owner is not null) return owner;
        }
        var physical = up.FirstOrDefault(a => a.Type is "Ethernet" or "Wi-Fi");
        return physical ?? up[0];
    }
}
