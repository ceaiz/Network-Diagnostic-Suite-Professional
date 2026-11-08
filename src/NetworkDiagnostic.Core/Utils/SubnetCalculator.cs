using System.Net;

namespace NetworkDiagnostic.Core.Utils;

/// <summary>Computed details of an IPv4 subnet.</summary>
public sealed record SubnetInfo(
    string IpAddress, int PrefixLength, string NetworkAddress, string BroadcastAddress,
    string SubnetMask, string WildcardMask, string FirstUsableHost, string LastUsableHost,
    long TotalAddresses, long UsableHosts, string AddressClass, string Scope,
    long BinaryMask, string NetworkPrefixBits);

/// <summary>
/// Pure IPv4 subnet math: CIDR parsing, network/broadcast/host range, wildcard mask,
/// address class, scope classification and subnet splitting. No I/O, fully testable.
/// </summary>
public static class SubnetCalculator
{
    /// <summary>
    /// Parses input in one of the forms "192.168.1.10/24", "192.168.1.0/255.255.255.0"
    /// or "192.168.1.10 255.255.255.0" and computes all subnet details.
    /// </summary>
    public static bool TryParse(string input, out SubnetInfo? info, out string error)
    {
        info = null;
        error = "";
        if (string.IsNullOrWhiteSpace(input)) { error = "Enter an address in the form 192.168.1.10/24."; return false; }

        var parts = input.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1 && parts[0].Contains(' '))
            parts = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Length > 2) { error = "Use the form address/prefix, e.g. 192.168.1.10/24."; return false; }
        if (!IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        { error = $"'{parts[0]}' is not a valid IPv4 address."; return false; }

        uint mask;
        if (parts.Length == 1) mask = 0xFFFFFFFFu;
        else if (byte.TryParse(parts[1], out var prefix))
        {
            if (prefix > 32) { error = "Prefix length must be between 0 and 32."; return false; }
            mask = prefix == 0 ? 0u : 0xFFFFFFFFu << (32 - prefix);
        }
        else if (IPAddress.TryParse(parts[1], out var maskIp) &&
                 maskIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            mask = IpToUint(maskIp);
            if (!IsContiguousMask(mask)) { error = "The subnet mask must be contiguous (e.g. 255.255.255.0)."; return false; }
        }
        else { error = "The suffix must be a prefix length (0-32) or a dotted subnet mask."; return false; }

        var ipValue = IpToUint(ip) & mask; // treat host bits as zeroed for the network address
        info = Build(ipValue, mask, prefixOf(mask));
        return true;
    }

    /// <summary>Splits a network into equal subnets with the given (larger) prefix length.</summary>
    public static bool TrySplit(string input, int newPrefix, out IReadOnlyList<SubnetInfo> subnets, out string error)
    {
        subnets = [];
        if (!TryParse(input, out var baseInfo, out error) || baseInfo is null) return false;
        if (newPrefix < baseInfo.PrefixLength || newPrefix > 32)
        { error = $"New prefix must be between {baseInfo.PrefixLength} and 32."; return false; }
        if (newPrefix > 26 && (1L << (32 - newPrefix)) * (1L << (newPrefix - baseInfo.PrefixLength)) > 4096)
        { error = "That split would produce more than 4096 subnets."; return false; }

        var mask = newPrefix == 0 ? 0u : 0xFFFFFFFFu << (32 - newPrefix);
        var count = 1L << (newPrefix - baseInfo.PrefixLength);
        var list = new List<SubnetInfo>();
        var start = IpToUint(IPAddress.Parse(baseInfo.NetworkAddress));
        var stride = 1u << (32 - newPrefix);
        for (long i = 0; i < count; i++)
            list.Add(Build(start + (uint)(i * stride), mask, newPrefix));
        subnets = list;
        return true;
    }

    private static SubnetInfo Build(uint network, uint mask, int prefix)
    {
        var broadcast = network | ~mask;
        var total = 1L << (32 - prefix);
        var usable = prefix >= 31 ? total : total - 2;
        var first = prefix >= 31 ? network : network + 1;
        var last = prefix >= 31 ? broadcast : broadcast - 1;
        var firstOctet = network >> 24;

        var addressClass = firstOctet < 128 ? "A" : firstOctet < 192 ? "B" : firstOctet < 224 ? "C" : firstOctet < 240 ? "D (multicast)" : "E (reserved)";
        var scope = (network & 0xFF000000u) == 0x0A000000u ? "Private (10.0.0.0/8)"
            : (network & 0xFFF00000u) == 0xAC100000u ? "Private (172.16.0.0/12)"
            : (network & 0xFFFF0000u) == 0xC0A80000u ? "Private (192.168.0.0/16)"
            : (network & 0xFFFF0000u) == 0xA9FE0000u ? "Link-local (169.254.0.0/16)"
            : (network & 0xFF000000u) == 0x7F000000u ? "Loopback (127.0.0.0/8)"
            : "Public";

        return new SubnetInfo(
            UintToIp(network), prefix, UintToIp(network), UintToIp(broadcast),
            UintToIp(mask), UintToIp(~mask), UintToIp(first), UintToIp(last),
            total, usable, addressClass, scope, mask, Convert.ToString(mask, 2));
    }

    private static int prefixOf(uint mask)
    {
        var p = 0;
        var m = mask;
        while ((m & 0x80000000u) != 0) { p++; m <<= 1; }
        return p;
    }

    private static bool IsContiguousMask(uint mask) => (~mask + 1 & ~mask) == 0; // mask+1 is a power of two

    public static uint IpToUint(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        return (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]);
    }

    private static string UintToIp(uint value) =>
        $"{value >> 24 & 0xFF}.{value >> 16 & 0xFF}.{value >> 8 & 0xFF}.{value & 0xFF}";
}
