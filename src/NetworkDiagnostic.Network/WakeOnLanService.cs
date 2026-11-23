using System.Net;
using System.Net.Sockets;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Wake-on-LAN (v1.9.0): builds and broadcasts the standard 102-byte magic
/// packet (6× 0xFF followed by the target MAC repeated 16 times) over UDP.
/// The packet builder and MAC parser are pure and unit-tested; the send is a
/// single broadcast datagram (default port 9, directed broadcast or
/// 255.255.255.255).
/// </summary>
public sealed class WakeOnLanService
{
    /// <summary>Parses "AA:BB:CC:DD:EE:FF", "AA-BB-…" and "AABBCCDDEEFF" forms.</summary>
    public static bool TryParseMac(string? text, out byte[] mac)
    {
        mac = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = text.Trim().Replace(":", "").Replace("-", "").Replace(".", "");
        if (hex.Length != 12) return false;
        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                return false;
            bytes[i] = b;
        }
        mac = bytes;
        return true;
    }

    public static byte[] BuildMagicPacket(byte[] mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        if (mac.Length != 6) throw new ArgumentException("A MAC address is exactly 6 bytes.", nameof(mac));
        var packet = new byte[102];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var repeat = 0; repeat < 16; repeat++)
            Array.Copy(mac, 0, packet, 6 + repeat * 6, 6);
        return packet;
    }

    /// <summary>Sends the magic packet; returns the broadcast address used.</summary>
    public static async Task<string> SendAsync(string macText, string broadcast = "255.255.255.255", int port = 9,
        CancellationToken ct = default)
    {
        if (!TryParseMac(macText, out var mac))
            throw new ArgumentException($"'{macText}' is not a valid MAC address.", nameof(macText));
        if (!IPAddress.TryParse(broadcast, out var address))
            throw new ArgumentException($"'{broadcast}' is not a valid broadcast IP address.", nameof(broadcast));
        var packet = BuildMagicPacket(mac);
        using var udp = new UdpClient();
        udp.EnableBroadcast = true;
        await udp.SendAsync(packet, new IPEndPoint(address, port), ct);
        return $"{address}:{port}";
    }
}
