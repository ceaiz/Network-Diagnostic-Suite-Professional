using System.Net;

namespace NetworkDiagnostic.Core.Utils;

/// <summary>Result of a subnet calculation for an IPv4 CIDR or address + mask pair.</summary>
public sealed record SubnetInfo(
    string Input, bool Valid, string Error,
    string Network, string Broadcast, string Netmask, string Wildcard,
    string FirstHost, string LastHost, int PrefixLength,
    long TotalAddresses, long UsableHosts,
    string AddressClass, string Scope, string BinaryMask, string NetworkInBinary);

/// <summary>
/// Pure IPv4 subnet calculator: CIDR notation or address + dotted mask in, all derived values out.
/// No network access, fully deterministic — safe for unit tests.
/// </summary>
public static class SubnetCalculator
{
    public static SubnetInfo Calculate(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return Fail(input, "Enter an address in CIDR form (192.168.1.10/24) or with a mask (192.168.1.10 255.255.255.0).");

        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 2)
            return Fail(input, "Too many parts. Use 'address/prefix' or 'address mask'.");

        string? prefixPart = null;
        var addressText = parts[0];
        if (parts.Length == 1 && addressText.Contains('/'))
        {
            var slash = addressText.IndexOf('/');
            prefixPart = addressText[(slash + 1)..];
            addressText = addressText[..slash];
        }

        if (!IPAddress.TryParse(addressText, out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return Fail(input, $"'{addressText}' is not a valid IPv4 address.");

        uint mask;
        if (parts.Length == 2)
        {
            if (!IPAddress.TryParse(parts[1], out var maskAddr) || maskAddr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                return Fail(input, $"'{parts[1]}' is not a valid dotted subnet mask.");
            mask = IpToUint(maskAddr);
            if (!IsValidMask(mask))
                return Fail(input, "The subnet mask is not contiguous (must be 1-bits followed by 0-bits).");
        }
        else if (prefixPart is not null)
        {
            if (!int.TryParse(prefixPart, out var parsedPrefix) || parsedPrefix is < 0 or > 32)
                return Fail(input, $"Prefix '{prefixPart}' is invalid — it must be 0-32.");
            mask = parsedPrefix == 0 ? 0u : uint.MaxValue << (32 - parsedPrefix);
        }
        else
        {
            mask = uint.MaxValue; // bare address = /32
        }

        var ip = IpToUint(address);
        var network = ip & mask;
        var broadcast = network | ~mask;
        var prefixLength = CountBits(mask);
        var total = 1L << (32 - prefixLength);
        // /31 and /32 are special (RFC 3021 / host routes): every address is usable.
        var usable = prefixLength >= 31 ? total : Math.Max(0, total - 2);
        var first = prefixLength >= 31 ? network : network + (total > 2 ? 1u : 0u);
        var last = prefixLength >= 31 ? broadcast : broadcast - (total > 2 ? 1u : 0u);

        return new SubnetInfo(
            input.Trim(), Valid: true, Error: "",
            Network: UintToIp(network), Broadcast: UintToIp(broadcast),
            Netmask: UintToIp(mask), Wildcard: UintToIp(~mask),
            FirstHost: UintToIp(first), LastHost: UintToIp(last), PrefixLength: prefixLength,
            TotalAddresses: total, UsableHosts: usable,
            AddressClass: ClassOf(ip), Scope: ScopeOf(ip),
            BinaryMask: ToBinary(mask), NetworkInBinary: ToBinary(network));
    }

    /// <summary>Splits a range into subnet chunks of the requested prefix length.</summary>
    public static IReadOnlyList<string> SplitRange(string cidr, int newPrefix)
    {
        var base_ = Calculate(cidr);
        if (!base_.Valid) return [base_.Error];
        if (newPrefix < base_.PrefixLength || newPrefix > 32)
            return [$"New prefix must be between {base_.PrefixLength} (current) and 32."];
        var result = new List<string>();
        var start = IpToUint(IPAddress.Parse(base_.Network));
        var size = 1u << (32 - newPrefix);
        var end = IpToUint(IPAddress.Parse(base_.Broadcast));
        for (var current = start; current <= end; current += size)
            result.Add($"{UintToIp(current)}/{newPrefix}");
        return result;
    }

    private static SubnetInfo Fail(string input, string error) =>
        new(input ?? "", Valid: false, Error: error, Network: "", Broadcast: "", Netmask: "", Wildcard: "",
            FirstHost: "", LastHost: "", PrefixLength: 0, TotalAddresses: 0, UsableHosts: 0,
            AddressClass: "-", Scope: "-", BinaryMask: "", NetworkInBinary: "");

    private static uint IpToUint(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    private static string UintToIp(uint value) =>
        $"{value >> 24 & 0xFF}.{value >> 16 & 0xFF}.{value >> 8 & 0xFF}.{value & 0xFF}";

    private static string ToBinary(uint value) =>
        Convert.ToString(value, 2).PadLeft(32, '0').Insert(8, ".").Insert(17, ".").Insert(26, ".");

    private static int CountBits(uint value)
    {
        var count = 0;
        while (value != 0) { count += (int)(value & 1); value >>= 1; }
        return count;
    }

    private static bool IsValidMask(uint mask)
    {
        // A valid mask is a run of 1s followed by a run of 0s: mask | (mask-1) must wrap to all ones.
        var inverted = ~mask;
        return inverted == 0 || ((inverted + 1) & inverted) == 0;
    }

    private static string ClassOf(uint ip) => (int)(ip >> 24) switch
    {
        <= 126 => "A", 127 => "A (loopback)", <= 191 => "B", <= 223 => "C",
        <= 239 => "D (multicast)", _ => "E (reserved)"
    };

    private static string ScopeOf(uint ip)
    {
        var b = ip >> 24 & 0xFF;
        var c = ip >> 16 & 0xFF;
        if (b == 10 || (b == 172 && c is >= 16 and <= 31) || (b == 192 && c == 168)) return "Private (RFC 1918)";
        if (b == 127) return "Loopback";
        if (b == 169 && c == 254) return "Link-local (APIPA)";
        if (b >= 224) return "Multicast / reserved";
        return "Public";
    }
}
