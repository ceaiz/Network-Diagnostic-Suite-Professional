using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>Link-layer framing of a captured frame.</summary>
public enum LinkFrameKind
{
    /// <summary>IEEE 802.3 / Ethernet II frame with a 14-byte header.</summary>
    Ethernet,

    /// <summary>Bare IP packet with no link-layer header (LINKTYPE_RAW).</summary>
    RawIp,

    /// <summary>DLT_NULL / DLT_LOOP framing: a 4-byte address-family header
    /// (little-endian on the platforms that produce it) followed by a bare IP packet.</summary>
    NullHeader,
}

/// <summary>Application/transport classification of a decoded packet.</summary>
public enum TrafficProtocol
{
    /// <summary>DNS (port 53).</summary>
    Dns,
    /// <summary>HTTPS (TCP port 443).</summary>
    Https,
    /// <summary>QUIC (UDP port 443).</summary>
    Quic,
    /// <summary>Plain HTTP (port 80).</summary>
    Http,
    /// <summary>DNS over TLS (port 853).</summary>
    DoT,
    /// <summary>SSH (port 22).</summary>
    Ssh,
    /// <summary>Other TCP traffic.</summary>
    Tcp,
    /// <summary>Other UDP traffic.</summary>
    Udp,
    /// <summary>ICMP (IPv4).</summary>
    Icmp,
    /// <summary>ICMPv6.</summary>
    IcmpV6,
    /// <summary>ARP.</summary>
    Arp,
    /// <summary>Anything else / undecodable transport.</summary>
    Other,
}

/// <summary>One decoded field shown in the packet detail view.</summary>
/// <param name="Name">Field name, e.g. "Tcp.Flags".</param>
/// <param name="Value">Human-readable field value.</param>
public sealed record PacketField(string Name, string Value);

/// <summary>A fully decoded packet for the Live Traffic Inspector.</summary>
/// <param name="Timestamp">Capture time, supplied by the caller (never by the decoder's clock).</param>
/// <param name="SourceAddress">Source IP as text, or source MAC for ARP/non-IP frames.</param>
/// <param name="DestinationAddress">Destination IP as text, or destination MAC for ARP/non-IP frames.</param>
/// <param name="SourcePort">Transport source port, when present.</param>
/// <param name="DestinationPort">Transport destination port, when present.</param>
/// <param name="Protocol">Classified protocol.</param>
/// <param name="Length">Frame length in bytes, as captured.</param>
/// <param name="IsOutbound">True when the source is a local address (set via the decoder's
/// <c>isLocalAddress</c> callback); false for inbound and non-IP frames.</param>
/// <param name="Details">Decoded fields for the detail view.</param>
/// <param name="SourceIp">Parsed source IP, or null for non-IP frames.</param>
/// <param name="DestinationIp">Parsed destination IP, or null for non-IP frames.</param>
/// <param name="AppInfo">Typed application-protocol parse (DNS/HTTP/TLS), when the
/// payload parsed as one; null otherwise. Added in v2.6.0.</param>
/// <param name="RawFrame">The raw frame bytes as captured (v2.6.0), retained so the
/// dissection tree, stream reconstruction and pcapng export can work from the
/// buffer alone. Capped at <see cref="MaxRawFrameBytes"/>; empty for packets
/// constructed without frame bytes (tests, synthetic rows). Compare against
/// <see cref="Length"/> to detect truncation.</param>
/// <param name="LinkKind">The link framing <see cref="RawFrame"/> actually uses.
/// When a driver mislabelled a raw-IP frame as Ethernet, this is the detected
/// kind (RawIp), not the reported one.</param>
/// <param name="ProcessName">Attributed process name, when the capture service
/// resolved one; null when unattributed or not set.</param>
/// <param name="MonotonicCaptureTicks">Monotonic capture stamp
/// (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> ticks) taken by
/// the capture service when the frame arrived, for capture-to-display
/// latency measurement (v2.7.0). Zero when the packet was not produced by
/// the live capture path (tests, offline files, synthetic rows). Unlike
/// <see cref="DateTimeOffset"/> timestamps this never jumps with wall-clock
/// adjustments, so latency deltas computed from it are exact.</param>
public sealed record DecodedPacket(
    DateTimeOffset Timestamp,
    string SourceAddress,
    string DestinationAddress,
    int? SourcePort,
    int? DestinationPort,
    TrafficProtocol Protocol,
    int Length,
    bool IsOutbound,
    IReadOnlyList<PacketField> Details,
    IPAddress? SourceIp,
    IPAddress? DestinationIp,
    AppProtocolInfo? AppInfo = null,
    ReadOnlyMemory<byte> RawFrame = default,
    LinkFrameKind LinkKind = LinkFrameKind.Ethernet,
    string? ProcessName = null,
    long MonotonicCaptureTicks = 0)
{
    /// <summary>
    /// Upper bound on retained raw frame bytes per packet. Memory bound for the
    /// capture buffer: the ring buffer holds at most 10,000 packets by default
    /// (100,000 at the configured maximum), so retained raw bytes are bounded by
    /// capacity × 16 KiB worst case — about 160 MB only at the absolute maximum
    /// capacity with every frame oversized; a default 10,000-packet buffer of
    /// typical ≤1,518-byte frames retains ≈15 MB. Frames longer than the cap
    /// keep their first <see cref="MaxRawFrameBytes"/> bytes (enough for full
    /// header dissection; <see cref="Length"/> keeps the true on-wire length).
    /// </summary>
    public const int MaxRawFrameBytes = 16_384;
}

/// <summary>
/// Pure, allocation-lean packet decoder. It never throws on malformed input:
/// undecodable frames return null and truncated optional payloads (DNS/TLS/HTTP
/// hints) are simply omitted from <see cref="DecodedPacket.Details"/>.
/// Direction (<see cref="DecodedPacket.IsOutbound"/>) is decided by the caller-supplied
/// <paramref name="isLocalAddress"/> callback applied to the source IP.
/// </summary>
public static class PacketDecoder
{
    /// <summary>Decodes one frame; returns null when the frame is undecodable.
    /// The returned packet retains the raw frame bytes (capped, see
    /// <see cref="DecodedPacket.MaxRawFrameBytes"/>) and the effective link kind.</summary>
    public static DecodedPacket? Decode(ReadOnlySpan<byte> frame, LinkFrameKind kind, DateTimeOffset timestamp, Func<IPAddress, bool> isLocalAddress)
    {
        ArgumentNullException.ThrowIfNull(isLocalAddress);
        try
        {
            var packet = kind switch
            {
                LinkFrameKind.Ethernet => DecodeEthernet(frame, timestamp, isLocalAddress),
                LinkFrameKind.NullHeader => frame.Length > 4
                    ? DecodeIp(frame[4..], timestamp, frame.Length, [], isLocalAddress)
                    : null,
                _ => DecodeRawIp(frame, timestamp, isLocalAddress),
            };
            if (packet is null) return null;
            // A frame the driver labelled Ethernet but the decoder recognised
            // as raw IP (Link.Detected detail) is stored as RawIp so pcapng
            // export and dissection use the framing the bytes actually have.
            var effectiveKind = kind == LinkFrameKind.Ethernet &&
                packet.Details.Any(static d => d.Name == "Link.Detected")
                ? LinkFrameKind.RawIp
                : kind;
            var raw = frame.Length <= DecodedPacket.MaxRawFrameBytes
                ? frame.ToArray()
                : frame[..DecodedPacket.MaxRawFrameBytes].ToArray();
            return packet with { RawFrame = raw, LinkKind = effectiveKind };
        }
        catch (Exception)
        {
            // Malformed input must never fault the capture thread.
            return null;
        }
    }

    /// <summary>
    /// Detects a bare IP packet in a buffer a driver labelled as Ethernet.
    /// Some capture drivers report a raw-IP link type (DLT_RAW) that does not
    /// survive the trip through the capture library's link-type enum, so the
    /// frame arrives framed as "Ethernet" while actually starting with the IP
    /// header (the v2.4.0 bug: destinations rendered as "45-00-00-28-…").
    /// The check is deliberately strict — the IP total length must account
    /// for the whole buffer — so a genuine Ethernet frame with an unknown
    /// EtherType cannot be misread as IP by accident.
    /// </summary>
    internal static bool LooksLikeRawIp(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 20) return false;
        var version = frame[0] >> 4;
        if (version == 4)
        {
            var ihl = (frame[0] & 0x0F) * 4;
            if (ihl < 20 || frame.Length < ihl) return false;
            var totalLength = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(2, 2));
            return totalLength == frame.Length;
        }
        if (version == 6)
        {
            if (frame.Length < 40) return false;
            var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(4, 2));
            return 40 + payloadLength == frame.Length;
        }
        return false;
    }

    private static DecodedPacket? DecodeEthernet(ReadOnlySpan<byte> frame, DateTimeOffset ts, Func<IPAddress, bool> isLocal)
    {
        if (frame.Length < 14) return null;
        var dstMac = FormatMac(frame[..6]);
        var srcMac = FormatMac(frame.Slice(6, 6));
        var etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(12, 2));
        var offset = 14;
        // Single 802.1Q VLAN tag.
        if (etherType == 0x8100)
        {
            if (frame.Length < 18) return null;
            etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(16, 2));
            offset = 18;
        }

        if (etherType is not (0x0800 or 0x86DD or 0x0806))
        {
            // Unknown EtherType: the driver may have mislabelled a raw-IP
            // frame as Ethernet (see LooksLikeRawIp). Only fall back when
            // the whole buffer is a self-consistent IP packet.
            if (LooksLikeRawIp(frame))
            {
                var sniffed = new List<PacketField>
                {
                    new("Link.Detected", "RawIp (driver reported Ethernet framing)"),
                };
                return DecodeIp(frame, ts, frame.Length, sniffed, isLocal);
            }
        }

        var details = new List<PacketField>
        {
            new("Ethernet.SourceMac", srcMac),
            new("Ethernet.DestinationMac", dstMac),
            new("Ethernet.EtherType", $"0x{etherType:X4}"),
        };

        if (etherType == 0x0806)
        {
            return DecodeArp(frame[offset..], ts, frame.Length, srcMac, dstMac, details);
        }

        if (etherType is 0x0800 or 0x86DD)
        {
            return DecodeIp(frame[offset..], ts, frame.Length, details, isLocal);
        }

        return new DecodedPacket(ts, srcMac, dstMac, null, null, TrafficProtocol.Other, frame.Length, false, details, null, null);
    }

    private static DecodedPacket? DecodeRawIp(ReadOnlySpan<byte> frame, DateTimeOffset ts, Func<IPAddress, bool> isLocal)
    {
        if (frame.Length == 0) return null;
        return DecodeIp(frame, ts, frame.Length, [], isLocal);
    }

    private static DecodedPacket? DecodeArp(ReadOnlySpan<byte> payload, DateTimeOffset ts, int frameLength, string srcMac, string dstMac, List<PacketField> details)
    {
        if (payload.Length >= 8)
        {
            var op = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6, 2));
            details.Add(new PacketField("Arp.Operation", op == 1 ? "Request (1)" : op == 2 ? "Reply (2)" : op.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (payload.Length >= 28)
            {
                var spa = new IPAddress(payload.Slice(14, 4).ToArray());
                var tpa = new IPAddress(payload.Slice(24, 4).ToArray());
                details.Add(new PacketField("Arp.SenderIp", spa.ToString()));
                details.Add(new PacketField("Arp.TargetIp", tpa.ToString()));
            }
        }
        return new DecodedPacket(ts, srcMac, dstMac, null, null, TrafficProtocol.Arp, frameLength, false, details, null, null);
    }

    private static DecodedPacket? DecodeIp(ReadOnlySpan<byte> packet, DateTimeOffset ts, int frameLength, List<PacketField> details, Func<IPAddress, bool> isLocal)
    {
        if (packet.Length == 0) return null;
        var version = packet[0] >> 4;
        return version switch
        {
            4 => DecodeIPv4(packet, ts, frameLength, details, isLocal),
            6 => DecodeIPv6(packet, ts, frameLength, details, isLocal),
            _ => null,
        };
    }

    private static DecodedPacket? DecodeIPv4(ReadOnlySpan<byte> packet, DateTimeOffset ts, int frameLength, List<PacketField> details, Func<IPAddress, bool> isLocal)
    {
        if (packet.Length < 20) return null;
        var ihl = (packet[0] & 0x0F) * 4;
        if (ihl < 20 || packet.Length < ihl) return null;
        var totalLength = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2, 2));
        var identification = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2));
        var flagsFrag = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(6, 2));
        var ttl = packet[8];
        var proto = packet[9];
        var src = new IPAddress(packet.Slice(12, 4).ToArray());
        var dst = new IPAddress(packet.Slice(16, 4).ToArray());

        details.Add(new PacketField("Ip.Version", "4"));
        details.Add(new PacketField("Ip.Ttl", ttl.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        details.Add(new PacketField("Ip.TotalLength", totalLength.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        details.Add(new PacketField("Ip.Identification", $"0x{identification:X4}"));
        var flags = (flagsFrag >> 13) & 0x7;
        var frag = flagsFrag & 0x1FFF;
        details.Add(new PacketField("Ip.FlagsFragment", $"flags=0x{flags:X} fragmentOffset={frag}"));

        var payload = packet[ihl..];
        if (totalLength >= ihl && totalLength <= packet.Length && totalLength > ihl)
        {
            payload = packet.Slice(ihl, totalLength - ihl);
        }
        return FinishTransport(proto, payload, ts, frameLength, details, src, dst, isLocal);
    }

    private static DecodedPacket? DecodeIPv6(ReadOnlySpan<byte> packet, DateTimeOffset ts, int frameLength, List<PacketField> details, Func<IPAddress, bool> isLocal)
    {
        if (packet.Length < 40) return null;
        var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2));
        var nextHeader = packet[6];
        var hopLimit = packet[7];
        var src = new IPAddress(packet.Slice(8, 16).ToArray());
        var dst = new IPAddress(packet.Slice(24, 16).ToArray());

        details.Add(new PacketField("Ip.Version", "6"));
        details.Add(new PacketField("Ip.HopLimit", hopLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        details.Add(new PacketField("Ip.TotalLength", (40 + payloadLength).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        details.Add(new PacketField("Ip.PayloadLength", payloadLength.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var payload = packet[40..];
        if (payloadLength > 0 && payloadLength <= payload.Length)
        {
            payload = payload[..payloadLength];
        }

        // Walk the extension-header chain (hop-by-hop, routing, fragment,
        // AH, destination options) so the transport header is found even
        // when the first next-header is not TCP/UDP/ICMPv6. Each header is
        // bounds-checked; a malformed chain degrades to "Other".
        var walked = 0;
        while (nextHeader is 0 or 43 or 44 or 51 or 60)
        {
            if (walked++ >= 8 || payload.Length < 2) break;
            if (nextHeader == 44) // Fragment: header is fixed 8 bytes.
            {
                if (payload.Length < 8) break;
                var fragOffset = (BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2)) >> 3) & 0x1FFF;
                var following = payload[0];
                payload = payload[8..];
                if (fragOffset != 0)
                {
                    // Non-first fragment: no transport header to decode.
                    details.Add(new PacketField("Ip.FragmentOffset", fragOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    return new DecodedPacket(ts, src.ToString(), dst.ToString(), null, null, TrafficProtocol.Other, frameLength, SafeIsLocal(isLocal, src), details, src, dst);
                }
                nextHeader = following;
                continue;
            }
            if (nextHeader == 51) // AH: length is in 4-byte units minus 2.
            {
                var ahBytes = (payload[1] + 2) * 4;
                if (payload.Length < ahBytes) break;
                nextHeader = payload[0];
                payload = payload[ahBytes..];
                continue;
            }
            // Hop-by-hop / routing / destination options: length in 8-byte units plus one.
            var extBytes = (payload[1] + 1) * 8;
            if (payload.Length < extBytes) break;
            nextHeader = payload[0];
            payload = payload[extBytes..];
        }
        if (walked > 0)
        {
            details.Add(new PacketField("Ip.ExtensionHeaders", walked.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        return FinishTransport(nextHeader, payload, ts, frameLength, details, src, dst, isLocal);
    }

    private static DecodedPacket FinishTransport(byte ipProtocol, ReadOnlySpan<byte> payload, DateTimeOffset ts, int frameLength, List<PacketField> details, IPAddress src, IPAddress dst, Func<IPAddress, bool> isLocal)
    {
        var outbound = SafeIsLocal(isLocal, src);
        switch (ipProtocol)
        {
            case 6: // TCP
                return DecodeTcp(payload, ts, frameLength, details, src, dst, outbound);
            case 17: // UDP
                return DecodeUdp(payload, ts, frameLength, details, src, dst, outbound);
            case 1:
                AddIcmpDetails(payload, details, "Icmp");
                return new DecodedPacket(ts, src.ToString(), dst.ToString(), null, null, TrafficProtocol.Icmp, frameLength, outbound, details, src, dst);
            case 58:
                AddIcmpDetails(payload, details, "IcmpV6");
                return new DecodedPacket(ts, src.ToString(), dst.ToString(), null, null, TrafficProtocol.IcmpV6, frameLength, outbound, details, src, dst);
            default:
                details.Add(new PacketField("Ip.Protocol", ipProtocol.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                return new DecodedPacket(ts, src.ToString(), dst.ToString(), null, null, TrafficProtocol.Other, frameLength, outbound, details, src, dst);
        }
    }

    private static DecodedPacket DecodeTcp(ReadOnlySpan<byte> segment, DateTimeOffset ts, int frameLength, List<PacketField> details, IPAddress src, IPAddress dst, bool outbound)
    {
        if (segment.Length < 20)
        {
            return new DecodedPacket(ts, src.ToString(), dst.ToString(), null, null, TrafficProtocol.Tcp, frameLength, outbound, details, src, dst);
        }
        var sport = BinaryPrimitives.ReadUInt16BigEndian(segment[..2]);
        var dport = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(2, 2));
        var seq = BinaryPrimitives.ReadUInt32BigEndian(segment.Slice(4, 4));
        var ack = BinaryPrimitives.ReadUInt32BigEndian(segment.Slice(8, 4));
        var dataOffset = (segment[12] >> 4) * 4;
        var flags = segment[13];
        var window = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(14, 2));

        details.Add(new PacketField("Tcp.Flags", FormatTcpFlags(flags)));
        details.Add(new PacketField("Tcp.Sequence", seq.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        details.Add(new PacketField("Tcp.Acknowledgment", ack.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        details.Add(new PacketField("Tcp.Window", window.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var protocol = ClassifyTcp(sport, dport);
        var payload = dataOffset >= 20 && segment.Length >= dataOffset ? segment[dataOffset..] : ReadOnlySpan<byte>.Empty;
        if (protocol == TrafficProtocol.Dns || sport == 53 || dport == 53)
        {
            protocol = TrafficProtocol.Dns;
        }
        var appInfo = AppProtocolParser.ParseForPorts(true, sport, dport, payload);
        AddAppDetails(appInfo, details);

        return new DecodedPacket(ts, src.ToString(), dst.ToString(), sport, dport, protocol, frameLength, outbound, details, src, dst, appInfo);
    }

    private static DecodedPacket DecodeUdp(ReadOnlySpan<byte> datagram, DateTimeOffset ts, int frameLength, List<PacketField> details, IPAddress src, IPAddress dst, bool outbound)
    {
        if (datagram.Length < 8)
        {
            return new DecodedPacket(ts, src.ToString(), dst.ToString(), null, null, TrafficProtocol.Udp, frameLength, outbound, details, src, dst);
        }
        var sport = BinaryPrimitives.ReadUInt16BigEndian(datagram[..2]);
        var dport = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(2, 2));
        var length = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(4, 2));
        details.Add(new PacketField("Udp.Length", length.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var protocol = ClassifyUdp(sport, dport);
        var payload = datagram[8..];
        var appInfo = protocol == TrafficProtocol.Dns
            ? AppProtocolParser.ParseForPorts(false, sport, dport, payload)
            : null;
        AddAppDetails(appInfo, details);
        return new DecodedPacket(ts, src.ToString(), dst.ToString(), sport, dport, protocol, frameLength, outbound, details, src, dst, appInfo);
    }

    /// <summary>
    /// Projects a typed <see cref="AppProtocolInfo"/> onto the flat detail
    /// fields the inspector has shown since v2.3 (same names and values), so
    /// existing consumers of <see cref="DecodedPacket.Details"/> are unaffected
    /// by the move to typed parsers in v2.6.
    /// </summary>
    private static void AddAppDetails(AppProtocolInfo? appInfo, List<PacketField> details)
    {
        switch (appInfo)
        {
            case { Dns: { } dns }:
                details.Add(new PacketField("Dns.IsResponse", dns.IsResponse ? "true" : "false"));
                if (dns.QueryName is not null && dns.QueryTypeName is not null)
                {
                    details.Add(new PacketField("Dns.QueryName", dns.QueryName));
                    details.Add(new PacketField("Dns.QueryType", dns.QueryTypeName));
                }
                break;
            case { Tls: { } tls }:
                if (tls.ServerName is not null)
                {
                    details.Add(new PacketField("Tls.ServerName", tls.ServerName));
                }
                break;
            case { Http: { } http }:
                if (http.Method is not null) details.Add(new PacketField("Http.Method", http.Method));
                if (http.IsResponse) details.Add(new PacketField("Http.Response", http.StatusLine));
                if (http.Host is not null) details.Add(new PacketField("Http.Host", http.Host));
                break;
        }
    }

    private static TrafficProtocol ClassifyTcp(int sport, int dport)
    {
        if (sport == 53 || dport == 53) return TrafficProtocol.Dns;
        if (sport == 853 || dport == 853) return TrafficProtocol.DoT;
        if (sport == 443 || dport == 443) return TrafficProtocol.Https;
        if (sport == 80 || dport == 80) return TrafficProtocol.Http;
        if (sport == 22 || dport == 22) return TrafficProtocol.Ssh;
        return TrafficProtocol.Tcp;
    }

    private static TrafficProtocol ClassifyUdp(int sport, int dport)
    {
        if (sport == 53 || dport == 53) return TrafficProtocol.Dns;
        if (sport == 853 || dport == 853) return TrafficProtocol.DoT;
        if (sport == 443 || dport == 443) return TrafficProtocol.Quic;
        if (sport == 80 || dport == 80) return TrafficProtocol.Http;
        if (sport == 22 || dport == 22) return TrafficProtocol.Ssh;
        return TrafficProtocol.Udp;
    }

    private static void AddIcmpDetails(ReadOnlySpan<byte> payload, List<PacketField> details, string prefix)
    {
        if (payload.Length >= 2)
        {
            details.Add(new PacketField($"{prefix}.Type", payload[0].ToString(System.Globalization.CultureInfo.InvariantCulture)));
            details.Add(new PacketField($"{prefix}.Code", payload[1].ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    private static bool SafeIsLocal(Func<IPAddress, bool> isLocal, IPAddress ip)
    {
        try { return isLocal(ip); }
        catch (Exception) { return false; }
    }

    private static string FormatMac(ReadOnlySpan<byte> mac) =>
        $"{mac[0]:X2}-{mac[1]:X2}-{mac[2]:X2}-{mac[3]:X2}-{mac[4]:X2}-{mac[5]:X2}";

    private static string FormatTcpFlags(byte flags)
    {
        var parts = new List<string>();
        if ((flags & 0x02) != 0) parts.Add("SYN");
        if ((flags & 0x10) != 0) parts.Add("ACK");
        if ((flags & 0x01) != 0) parts.Add("FIN");
        if ((flags & 0x04) != 0) parts.Add("RST");
        if ((flags & 0x08) != 0) parts.Add("PSH");
        if ((flags & 0x20) != 0) parts.Add("URG");
        if ((flags & 0x40) != 0) parts.Add("ECE");
        if ((flags & 0x80) != 0) parts.Add("CWR");
        return parts.Count == 0 ? "NONE" : string.Join(",", parts);
    }

}
