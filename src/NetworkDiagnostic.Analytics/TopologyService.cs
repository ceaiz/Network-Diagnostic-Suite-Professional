using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>
/// Builds a topology graph from verified information only: local adapters, the default gateway
/// and ICMP-verified LAN devices. The gateway-to-device relation is drawn dashed (inferred),
/// while local-to-gateway and local-to-device links are drawn solid (verified by measurement).
/// </summary>
public sealed class TopologyService : ITopologyService
{
    public Task<TopologyGraph> BuildAsync(NetworkInventory inventory, IReadOnlyList<LanHost> lanHosts, CancellationToken ct = default)
    {
        var nodes = new List<TopologyNode>();
        var edges = new List<TopologyEdge>();

        var local = inventory.Adapters.FirstOrDefault(a => a.Status == "Up" && a.IPv4.Count > 0);
        var localIp = local?.IPv4.FirstOrDefault() ?? "unknown";
        nodes.Add(new TopologyNode("local", Environment.MachineName, localIp, local?.MacAddress, "Local", true, null, 0.5, 0.15));

        var gateway = inventory.DefaultGateway;
        var gatewayReachable = false;
        if (!string.IsNullOrEmpty(gateway))
        {
            var gatewayHost = lanHosts.FirstOrDefault(h => h.Address == gateway);
            gatewayReachable = gatewayHost?.Responded ?? false;
            nodes.Add(new TopologyNode("gateway", "Default gateway", gateway, null, "Gateway", gatewayReachable,
                gatewayHost?.LatencyMs, 0.5, 0.75));
            edges.Add(new TopologyEdge("local", "gateway", "default route", gatewayReachable));
        }

        var devices = lanHosts.Where(h => h.Responded && h.Address != gateway).Take(60).ToList();
        var count = devices.Count;
        for (var i = 0; i < count; i++)
        {
            var host = devices[i];
            // NOTE: the divisor must be double — integer division here collapsed every
            // device onto the same angle (only the last one moved), which looked like a
            // precision bug with overlapping nodes.
            var angle = count == 1 ? Math.PI / 2 : Math.PI * (0.15 + 0.7 * i / (double)Math.Max(1, count - 1));
            var x = 0.5 + 0.42 * Math.Cos(angle);
            var y = 0.78 + 0.22 * Math.Sin(angle);
            nodes.Add(new TopologyNode($"lan_{host.Address}", host.Hostname ?? host.Address, host.Address,
                host.MacAddress, "LanDevice", host.Responded, host.LatencyMs, x, y));
            edges.Add(new TopologyEdge("local", $"lan_{host.Address}", "same subnet (ICMP verified)", true));
        }

        return Task.FromResult(new TopologyGraph(nodes, edges, DateTimeOffset.UtcNow));
    }
}
