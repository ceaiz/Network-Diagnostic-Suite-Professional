using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetworkDiagnostic.Network;

/// <summary>
/// One capture-adapter candidate for ranked selection (v2.9.2, Bug 1).
/// Built from the OS adapter list; <see cref="OwnsDefaultRoute"/> is set
/// when the adapter owns the source address the OS itself picks for a
/// public destination — the strongest available signal for "this adapter
/// actually carries the machine's traffic", and the one that makes a
/// VPN tunnel adapter the right choice while the VPN owns the route.
/// </summary>
public sealed record CaptureAdapterCandidate(
    string Name,
    string Description,
    string IPv4,
    bool IsUp,
    bool IsLoopback,
    bool IsVirtual,
    bool IsVpnTunnel,
    bool OwnsDefaultRoute)
{
    /// <summary>One-line display for the adapter dropdown / logs:
    /// description, IPv4, and markers for the default route, VPN and
    /// virtual adapters.</summary>
    public string DisplayText
    {
        get
        {
            var label = string.IsNullOrWhiteSpace(Description) ? Name : Description;
            var markers = new List<string>();
            if (OwnsDefaultRoute) markers.Add("default route");
            if (IsVpnTunnel) markers.Add("VPN");
            if (IsVirtual) markers.Add("virtual");
            return markers.Count == 0
                ? $"{label} — {IPv4}"
                : $"{label} — {IPv4} ({string.Join(", ", markers)})";
        }
    }
}

/// <summary>
/// v2.9.2 (Bug 1): ranked capture-adapter selection. The pre-2.9.2
/// <see cref="LiveCaptureService.ResolveDefaultInterface"/> returned the
/// first Up, non-loopback IPv4 address it found — on the owner's machine
/// (Windscribe VPN up, traffic inside the tunnel) that is routinely the
/// WRONG adapter: capture opens fine, the loop runs, and zero frames ever
/// arrive, which the watchdog then misread as a pipeline stall. Ranking
/// puts the adapter that owns the default route first; VPN/TUN adapters
/// are first-class candidates exactly when they own that route; purely
/// virtual adapters (Hyper-V/VMware/VirtualBox plumbing) rank last and
/// loopback/down/address-less adapters are not candidates at all.
/// </summary>
public static class CaptureAdapterRanker
{
    private static readonly string[] VirtualTokens =
        ["Hyper-V", "vEthernet", "VMware", "VirtualBox", "Virtual Adapter", "Host-Only", "Bluetooth"];

    private static readonly string[] VpnTokens =
        ["Wintun", "TAP-Windows", "TAP Adapter", "WireGuard", "Windscribe", "OpenVPN", "TUN", "VPN"];

    /// <summary>Orders usable candidates best-first. Pure: the same input
    /// always yields the same order, so the probing sequence and the
    /// dropdown order are deterministic and unit-testable.</summary>
    public static IReadOnlyList<CaptureAdapterCandidate> Rank(
        IEnumerable<CaptureAdapterCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates
            .Where(c => c.IsUp && !c.IsLoopback && !string.IsNullOrWhiteSpace(c.IPv4))
            .OrderBy(c => Category(c))
            .ThenBy(c => c.Description, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.IPv4, StringComparer.Ordinal)
            .ToList();
    }

    // Lower is better. The default-route owner wins outright — including
    // a VPN tunnel that owns the route. Then physical adapters, then a
    // VPN that does not own the route (it may still carry app traffic),
    // then virtual plumbing.
    private static int Category(CaptureAdapterCandidate c) =>
        c.OwnsDefaultRoute ? 0
        : c.IsVpnTunnel ? 2
        : c.IsVirtual ? 3
        : 1;

    /// <summary>Enumerates the machine's adapters as candidates,
    /// detecting the default-route owner via the OS's own route choice.
    /// Never throws: enumeration problems yield an empty list and the
    /// caller falls back to its existing failure classification.</summary>
    public static IReadOnlyList<CaptureAdapterCandidate> Enumerate()
    {
        var result = new List<CaptureAdapterCandidate>();
        try
        {
            var defaultRouteIp = GetDefaultRouteSourceAddress();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                string? ipv4 = null;
                try
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            ipv4 = ua.Address.ToString();
                            break;
                        }
                    }
                }
                catch (NetworkInformationException)
                {
                    // An adapter whose properties cannot be read is not a candidate.
                }
                if (ipv4 is null) continue;

                var haystack = ni.Name + " " + ni.Description;
                result.Add(new CaptureAdapterCandidate(
                    ni.Name,
                    ni.Description,
                    ipv4,
                    ni.OperationalStatus == OperationalStatus.Up,
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback,
                    ContainsAny(haystack, VirtualTokens),
                    ContainsAny(haystack, VpnTokens),
                    defaultRouteIp is not null &&
                        string.Equals(ipv4, defaultRouteIp, StringComparison.Ordinal)));
            }
        }
        catch (NetworkInformationException)
        {
            // No readable adapter list at all — empty candidates.
        }
        return result;
    }

    /// <summary>The local source address the OS route table selects for
    /// a public destination, or null when there is no route. A UDP
    /// "connect" performs the route lookup without sending any packet.</summary>
    public static string? GetDefaultRouteSourceAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch (SocketException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private static bool ContainsAny(string haystack, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
