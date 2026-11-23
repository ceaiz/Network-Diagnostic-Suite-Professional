using System.Net;
using System.Net.Sockets;

namespace NetworkDiagnostic.Network;

/// <summary>Result of an NTP clock-offset check (v1.9.0).</summary>
public sealed record NtpCheckResult(string Server, double OffsetMs, double RoundTripMs, DateTimeOffset ServerTime);

/// <summary>
/// NTP clock check (v1.9.0): a single SNTP (RFC 4330) exchange against a
/// time server on UDP/123. The offset follows the standard formula
/// offset = ((t1 - t0) + (t2 - t3)) / 2 over the client's send/receive and
/// the server's receive/transmit timestamps. Packet build/parse are pure
/// and unit-tested; only the exchange touches the network.
/// </summary>
public sealed class NtpService
{
    private static readonly DateTimeOffset NtpEpoch = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static byte[] BuildRequest(DateTimeOffset clientSendTime)
    {
        var packet = new byte[48];
        packet[0] = 0x1B; // LI=0, version=3, mode=3 (client)
        WriteTimestamp(packet, 40, clientSendTime);
        return packet;
    }

    /// <summary>Computes offset/round-trip from a 48-byte response. Throws
    /// <see cref="InvalidDataException"/> for a malformed or non-server packet.</summary>
    public static NtpCheckResult ParseResponse(string server, byte[] response,
        DateTimeOffset clientSendTime, DateTimeOffset clientReceiveTime)
    {
        if (response is null || response.Length < 48)
            throw new InvalidDataException("The NTP response was too short.");
        if ((response[0] & 0x07) != 4)
            throw new InvalidDataException("The NTP response was not a server reply.");
        var serverReceive = ReadTimestamp(response, 32);
        var serverTransmit = ReadTimestamp(response, 40);
        if (serverTransmit == default)
            throw new InvalidDataException("The NTP response carried no transmit timestamp.");
        var offset = ((serverReceive - clientSendTime) + (serverTransmit - clientReceiveTime)) / 2;
        var roundTrip = (clientReceiveTime - clientSendTime) - (serverTransmit - serverReceive);
        return new NtpCheckResult(server, offset.TotalMilliseconds, roundTrip.TotalMilliseconds, serverTransmit);
    }

    public static async Task<NtpCheckResult> CheckAsync(string server = "pool.ntp.org", int timeoutMs = 3000,
        CancellationToken ct = default)
    {
        var host = string.IsNullOrWhiteSpace(server) ? "pool.ntp.org" : server.Trim();
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        var endpoint = new IPEndPoint(addresses[0], 123);
        using var udp = new UdpClient(endpoint.AddressFamily);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        var sendTime = DateTimeOffset.UtcNow;
        await udp.SendAsync(BuildRequest(sendTime), endpoint, timeout.Token);
        var received = await udp.ReceiveAsync(timeout.Token);
        var receiveTime = DateTimeOffset.UtcNow;
        return ParseResponse(host, received.Buffer, sendTime, receiveTime);
    }

    private static void WriteTimestamp(byte[] buffer, int offset, DateTimeOffset time)
    {
        var elapsed = time - NtpEpoch;
        var seconds = (uint)elapsed.TotalSeconds;
        var fraction = (uint)((elapsed.TotalSeconds - seconds) * 4294967296.0);
        buffer[offset] = (byte)(seconds >> 24);
        buffer[offset + 1] = (byte)(seconds >> 16);
        buffer[offset + 2] = (byte)(seconds >> 8);
        buffer[offset + 3] = (byte)seconds;
        buffer[offset + 4] = (byte)(fraction >> 24);
        buffer[offset + 5] = (byte)(fraction >> 16);
        buffer[offset + 6] = (byte)(fraction >> 8);
        buffer[offset + 7] = (byte)fraction;
    }

    private static DateTimeOffset ReadTimestamp(byte[] buffer, int offset)
    {
        uint seconds = ((uint)buffer[offset] << 24) | ((uint)buffer[offset + 1] << 16)
            | ((uint)buffer[offset + 2] << 8) | buffer[offset + 3];
        uint fraction = ((uint)buffer[offset + 4] << 24) | ((uint)buffer[offset + 5] << 16)
            | ((uint)buffer[offset + 6] << 8) | buffer[offset + 7];
        if (seconds == 0 && fraction == 0) return default;
        return NtpEpoch.AddSeconds(seconds + fraction / 4294967296.0);
    }
}
