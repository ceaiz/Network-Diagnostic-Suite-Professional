using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Analytics;

/// <summary>
/// Builds a topology graph from verified information only.
/// v1.2.0 accuracy rules:
///  · The local machine always connects to the default gateway with a solid "default route" edge.
///  · Every discovered LAN device hangs off the gateway (that is how a switched LAN physically
///    works) — the link is solid when the device answered ICMP, otherwise dashed (inferred).
///  · Devices are classified by open clues (gateway vendor, hostname) so the map can draw
///    meaningful icons; when no clue exists the node stays a generic device.
///  · Layout: gateway in the centre, local machine on the left, devices fanned on the right.
/// </summary>
public sealed class TopologyService : ITopologyService
{
    public Task<TopologyGraph> BuildAsync(NetworkInventory inventory, IReadOnlyList<LanHost> lanHosts, CancellationToken ct = default)
    {
        var nodes = new List<TopologyNode>();
        var edges = new List<TopologyEdge>();

        var local = PickPrimaryAdapter(inventory);
        var localIp = local?.IPv4.FirstOrDefault() ?? "unknown";
        var subnet = GuessLocalPrefix(localIp);
        nodes.Add(new TopologyNode("local", Environment.MachineName, localIp, local?.MacAddress, "Local", true, null, 0.14, 0.5));

        var gateway = inventory.DefaultGateway;
        var gatewayId = "gateway";
        if (!string.IsNullOrEmpty(gateway))
        {
            var gatewayHost = lanHosts.FirstOrDefault(h => h.Address == gateway);
            var gatewayReachable = gatewayHost?.Responded ?? false;
            var gatewayLabel = GuessDeviceLabel(gatewayHost, "Router / Gateway");
            nodes.Add(new TopologyNode(gatewayId, gatewayLabel, gateway, gatewayHost?.MacAddress, "Gateway",
                gatewayReachable, gatewayHost?.LatencyMs, 0.5, 0.5));
            edges.Add(new TopologyEdge("local", gatewayId, "default route", true));
        }
        else
        {
            // No default gateway detected: draw an unknown-router placeholder so the
            // topology never silently drops the most important device.
            nodes.Add(new TopologyNode(gatewayId, "Gateway (not detected)", "?", null, "Gateway", false, null, 0.5, 0.5));
            edges.Add(new TopologyEdge("local", gatewayId, "default route (inferred)", false));
        }

        var devices = lanHosts.Where(h => h.Responded && h.Address != gateway).Take(60).ToList();
        // Verified device IPs that share the local subnet; anything else is still drawn but
        // explicitly marked inferred, keeping the graph honest.
        for (var i = 0; i < devices.Count; i++)
        {
            var host = devices[i];
            var angle = devices.Count == 1 ? 0 : (-0.9 + 1.8 * i / (devices.Count - 1));
            var x = 0.86 + 0.10 * Math.Cos(angle);
            var y = 0.5 + 0.42 * Math.Sin(angle);
            var sameSubnet = subnet is null || host.Address.StartsWith(subnet, StringComparison.Ordinal);
            var label = GuessDeviceLabel(host, host.Hostname ?? host.Address);
            nodes.Add(new TopologyNode($"lan_{host.Address}", label, host.Address, host.MacAddress,
                "LanDevice", host.Responded, host.LatencyMs, x, y));
            edges.Add(new TopologyEdge(gatewayId, $"lan_{host.Address}",
                sameSubnet ? "same subnet (ICMP verified)" : "discovered host",
                sameSubnet && host.Responded));
        }

        return Task.FromResult(new TopologyGraph(nodes, edges, DateTimeOffset.UtcNow));
    }

    private static AdapterInfoModel? PickPrimaryAdapter(NetworkInventory inventory) =>
        inventory.Adapters.FirstOrDefault(a => a.Status == "Up" && a.IPv4.Count > 0 && a.Gateways.Count > 0)
        ?? inventory.Adapters.FirstOrDefault(a => a.Status == "Up" && a.IPv4.Count > 0);

    /// <summary>Returns the first three octets ("192.168.1") of an IPv4 address string.</summary>
    private static string? GuessLocalPrefix(string? ipv4)
    {
        if (!System.Net.IPAddress.TryParse(ipv4, out var a) || a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;
        var parts = ipv4!.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}" : null;
    }

    /// <summary>Best-effort device classification from hostname/MAC clues — never fabricated.</summary>
    private static string GuessDeviceLabel(LanHost? host, string fallback)
    {
        if (host is null) return fallback;
        var name = (host.Hostname ?? string.Empty).ToLowerInvariant();
        var mac = (host.MacAddress ?? string.Empty).Replace(":", "").Replace("-", "").ToUpperInvariant();
        if (name.Contains("router") || name.Contains("gateway") || name.Contains("fritz") || name.Contains("tplink") || name.Contains("mikrotik"))
            return "Router / AP — " + (host.Hostname ?? fallback);
        if (mac.StartsWith("B827EB") || name.Contains("raspberry")) return "Raspberry Pi — " + (host.Hostname ?? host.Address);
        if (name.Contains("iphone") || name.Contains("android") || name.Contains("pixel") || name.Contains("galaxy") || name.Contains("phone"))
            return "Phone — " + (host.Hostname ?? host.Address);
        if (name.Contains("nas") || name.Contains("synology") || name.Contains("truenas")) return "NAS — " + (host.Hostname ?? host.Address);
        if (name.Contains("printer") || name.Contains("epson") || name.Contains("hp ") || name.Contains("canon")) return "Printer — " + (host.Hostname ?? host.Address);
        if (name.Contains("tv") || name.Contains("shield")) return "TV / Media — " + (host.Hostname ?? host.Address);
        if (name.Contains("laptop") || name.Contains("desktop") || name.Contains("pc-") || name.Contains("-pc") || name.Contains("notebook"))
            return "Computer — " + (host.Hostname ?? host.Address);
        return fallback;
    }
}
