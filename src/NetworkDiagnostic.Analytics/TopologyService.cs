using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>
/// Builds a topology graph from verified information only: local adapters, the default gateway
/// and ICMP-verified LAN devices. Since v2.1.0 the layout is radial: the gateway sits in the
/// centre, discovered devices are placed evenly on a ring around it (star layout, dashed
/// inferred relation), the local machine links to the gateway, and every node carries a
/// <see cref="TopologyNodeHealth"/> band (green/yellow/red on the live map) classified from
/// its measured latency. A missing gateway is still drawn as an unreachable placeholder so
/// the map never loses its centre.
/// </summary>
public sealed class TopologyService : ITopologyService
{
    public Task<TopologyGraph> BuildAsync(NetworkInventory inventory, IReadOnlyList<LanHost> lanHosts, CancellationToken ct = default)
    {
        var nodes = new List<TopologyNode>();
        var edges = new List<TopologyEdge>();

        var local = inventory.Adapters.FirstOrDefault(a => a.Status == "Up" && a.IPv4.Count > 0);
        var localIp = local is not null && local.IPv4.Count > 0 ? local.IPv4[0] : "unknown";
        // Radial layout (v2.1.0): gateway in the centre, local machine just
        // above it, devices evenly spaced on a ring around the gateway.
        nodes.Add(new TopologyNode("local", Environment.MachineName, localIp, local?.MacAddress, "Local", true, null, 0.5, 0.22,
            TopologyNodeHealth.Ok));

        var gateway = inventory.DefaultGateway;
        if (!string.IsNullOrEmpty(gateway))
        {
            var gatewayHost = lanHosts.FirstOrDefault(h => h.Address == gateway);
            var gatewayReachable = gatewayHost?.Responded ?? false;
            nodes.Add(new TopologyNode("gateway", "Default gateway", gateway, null, "Gateway",
                gatewayReachable, gatewayHost?.LatencyMs, 0.5, 0.5,
                TopologyHealth.Classify(gatewayReachable, gatewayHost?.LatencyMs)));
            edges.Add(new TopologyEdge("local", "gateway", "default route", gatewayReachable));
        }
        else
        {
            // Placeholder keeps the map centred even when the default gateway cannot be read.
            nodes.Add(new TopologyNode("gateway", "Default gateway", "?", null, "Gateway", false, null, 0.5, 0.5,
                TopologyNodeHealth.Down));
            edges.Add(new TopologyEdge("local", "gateway", "default route (unavailable)", false));
        }

        var devices = lanHosts.Where(h => h.Responded && h.Address != gateway).Take(60).ToList();
        var count = devices.Count;
        for (var i = 0; i < count; i++)
        {
            var host = devices[i];
            // Even ring placement, starting at the top and going clockwise.
            var angle = -Math.PI / 2 + 2 * Math.PI * i / Math.Max(count, 1);
            var x = 0.5 + 0.38 * Math.Cos(angle);
            var y = 0.5 + 0.36 * Math.Sin(angle);
            nodes.Add(new TopologyNode($"lan_{host.Address}", Classify(host), host.Address,
                host.MacAddress, "LanDevice", host.Responded, host.LatencyMs, x, y,
                TopologyHealth.Classify(host.Responded, host.LatencyMs)));
            edges.Add(new TopologyEdge("gateway", $"lan_{host.Address}", "same subnet (ICMP verified)", true));
        }

        return Task.FromResult(new TopologyGraph(nodes, edges, DateTimeOffset.UtcNow));
    }

    /// <summary>Guesses a friendly device type from the hostname; falls back to the raw name.</summary>
    internal static string Classify(LanHost host)
    {
        var name = host.Hostname;
        if (string.IsNullOrWhiteSpace(name)) return host.Address;
        var hint = name.ToLowerInvariant();
        var label = hint switch
        {
            var h when Contains(h, "iphone", "android", "phone", "galaxy", "pixel", "mi ", "redmi") => "Phone",
            var h when Contains(h, "ipad", "tablet", "tab ") => "Tablet",
            var h when Contains(h, "laptop", "macbook", "notebook", "thinkpad", "ideapad", "vivobook") => "Laptop",
            var h when Contains(h, "tv", "shield", "appletv", "applet v", "firetv") => "TV",
            var h when Contains(h, "ps5", "ps4", "xbox", "switch", "playstation", "nintendo") => "Console",
            var h when Contains(h, "router", "gateway", "openwrt", "mikrotik", "tplink", "tp-link") => "Router",
            var h when Contains(h, "cam", "nest", "bulb", "hue", "sensor", "printer") => "IoT",
            _ => null
        };
        return label is null ? name : $"{label} · {name}";
    }

    private static bool Contains(string haystack, params string[] needles) =>
        needles.Any(haystack.Contains);
}
