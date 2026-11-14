using System.Net;

namespace NetworkDiagnostic.Network;

public enum NatKind { Unknown, Direct, SingleNat, DoubleNat, Cgnat }

/// <summary>NAT topology verdict (v1.9.0) with the evidence behind it.</summary>
public sealed record NatAnalysis(NatKind Kind, string Summary, IReadOnlyList<string> Evidence);

/// <summary>
/// CGNAT / double-NAT detection (v1.9.0). Pure classification over the first
/// hops of a traceroute to a public target plus the public IP:
///   - no private hop before the public Internet  → direct connection
///   - one private hop, then public                → single NAT (typical router)
///   - a 100.64.0.0/10 hop                         → ISP carrier-grade NAT
///   - two or more private (RFC 1918) hops         → double NAT
/// CGNAT wins over double NAT when both patterns appear, because the
/// 100.64 hop is the decisive evidence. Timed-out hops are skipped — the
/// classification only uses hops that actually answered.
/// </summary>
public static class NatAnalyzer
{
    public static bool IsPrivate(IPAddress address) =>
        address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
        IsPrivate(address.GetAddressBytes());

    public static bool IsPrivate(byte[] b) =>
        b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168));

    public static bool IsCgnat(IPAddress address) =>
        address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
        IsCgnat(address.GetAddressBytes());

    public static bool IsCgnat(byte[] b) => b.Length == 4 && b[0] == 100 && b[1] is >= 64 and <= 127;

    public static NatAnalysis Classify(IReadOnlyList<string?> hopAddresses, string? publicIp)
    {
        var evidence = new List<string>();
        var hops = new List<IPAddress>();
        foreach (var hop in hopAddresses)
        {
            if (!string.IsNullOrWhiteSpace(hop) && IPAddress.TryParse(hop, out var ip)
                && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                hops.Add(ip);
        }
        if (publicIp is not null) evidence.Add($"Public IP: {publicIp}");
        if (hops.Count == 0)
            return new NatAnalysis(NatKind.Unknown,
                "No traceroute hop answered, so the NAT topology cannot be determined.", evidence);

        var privateHops = 0;
        var cgnatSeen = false;
        foreach (var hop in hops)
        {
            if (IsCgnat(hop))
            {
                cgnatSeen = true;
                evidence.Add($"Hop {hop} is in the CGNAT range 100.64.0.0/10.");
                break;
            }
            if (IsPrivate(hop))
            {
                privateHops++;
                evidence.Add($"Hop {hop} is a private (RFC 1918) address.");
                continue;
            }
            evidence.Add($"Hop {hop} is a public address — the private part of the path ends here.");
            break;
        }

        if (cgnatSeen)
            return new NatAnalysis(NatKind.Cgnat,
                "Carrier-grade NAT detected: your ISP translates addresses in the 100.64.0.0/10 range, so the public IP is shared and inbound port forwarding cannot work.", evidence);
        return privateHops switch
        {
            0 => new NatAnalysis(NatKind.Direct,
                "Direct connection: the first answering hop is already a public address, so there is no NAT between this device and the Internet.", evidence),
            1 => new NatAnalysis(NatKind.SingleNat,
                "Single NAT: one private hop (your router) before the public Internet — the normal home/office setup.", evidence),
            _ => new NatAnalysis(NatKind.DoubleNat,
                $"Double NAT detected: {privateHops} private hops before the public Internet (for example a router behind another router or an ISP modem in router mode). This can break port forwarding, UPnP and some VPN/game traffic.", evidence)
        };
    }
}
