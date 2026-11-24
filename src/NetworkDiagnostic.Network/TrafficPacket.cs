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
    IPAddress? DestinationIp);

/// <summary>
/// Pure, allocation-lean packet decoder. It never throws on malformed input:
/// undecodable frames return null and truncated optional payloads (DNS/TLS/HTTP
/// hints) are simply omitted from <see cref="DecodedPacket.Details"/>.
/// Direction (<see cref="DecodedPacket.IsOutbound"/>) is decided by the caller-supplied
/// <paramref name="isLocalAddress"/> callback applied to the source IP.
/// </summary>
public static class PacketDecoder
{
    /// <summary>Decodes one frame; returns null when the frame is undecodable.</summary>
    public static DecodedPacket? Decode(ReadOnlySpan<byte> frame, LinkFrameKind kind, DateTimeOffset timestamp, Func<IPAddress, bool> isLocalAddress)
    {
        ArgumentNullException.ThrowIfNull(isLocalAddress);
        try
        {
            return kind switch
            {
                LinkFrameKind.Ethernet => DecodeEthernet(frame, timestamp, isLocalAddress),
                LinkFrameKind.NullHeader => frame.Length > 4
                    ? DecodeIp(frame[4..], timestamp, frame.Length, [], isLocalAddress)
                    : null,
                _ => DecodeRawIp(frame, timestamp, isLocalAddress),
            };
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
    private static bool LooksLikeRawIp(ReadOnlySpan<byte> frame)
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
            // TCP DNS is length-prefixed; try both raw and prefixed forms.
            if (payload.Length >= 2)
            {
                var len = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
                if (len == payload.Length - 2) TryAddDnsDetails(payload[2..], details);
                else TryAddDnsDetails(payload, details);
            }
            protocol = TrafficProtocol.Dns;
        }
        else if (dport == 443 || sport == 443)
        {
            TryAddTlsDetails(payload, details);
        }
        else if (dport == 80 || sport == 80)
        {
            TryAddHttpDetails(payload, details);
        }

        return new DecodedPacket(ts, src.ToString(), dst.ToString(), sport, dport, protocol, frameLength, outbound, details, src, dst);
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
        if (protocol == TrafficProtocol.Dns)
        {
            TryAddDnsDetails(payload, details);
        }
        return new DecodedPacket(ts, src.ToString(), dst.ToString(), sport, dport, protocol, frameLength, outbound, details, src, dst);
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

    // ------------------------------------------------------------------ DNS

    private static void TryAddDnsDetails(ReadOnlySpan<byte> payload, List<PacketField> details)
    {
        try
        {
            if (payload.Length < 12) return;
            var flags = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
            var isResponse = (flags & 0x8000) != 0;
            var qd = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(4, 2));
            details.Add(new PacketField("Dns.IsResponse", isResponse ? "true" : "false"));
            if (qd == 0) return;
            var pos = 12;
            var name = ReadDnsName(payload, ref pos);
            if (name is null || pos + 4 > payload.Length) return;
            var qtype = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
            details.Add(new PacketField("Dns.QueryName", name));
            details.Add(new PacketField("Dns.QueryType", DnsTypeName(qtype)));
        }
        catch (Exception)
        {
            // Best-effort hint only.
        }
    }

    private static string? ReadDnsName(ReadOnlySpan<byte> payload, ref int pos)
    {
        var sb = new StringBuilder();
        var guard = 0;
        while (pos < payload.Length && guard++ < 128)
        {
            var len = payload[pos++];
            if (len == 0) break;
            if ((len & 0xC0) != 0) return null; // compression in a question name: bail out
            if (pos + len > payload.Length) return null;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.ASCII.GetString(payload.Slice(pos, len)));
            pos += len;
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    private static string DnsTypeName(ushort qtype) => qtype switch
    {
        1 => "A",
        28 => "AAAA",
        5 => "CNAME",
        15 => "MX",
        16 => "TXT",
        2 => "NS",
        12 => "PTR",
        6 => "SOA",
        65 => "HTTPS",
        _ => qtype.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    // ------------------------------------------------------------------ TLS

    private static void TryAddTlsDetails(ReadOnlySpan<byte> payload, List<PacketField> details)
    {
        try
        {
            // TLS record: type(1)=22, version(2), length(2); handshake: type(1)=1, length(3)
            if (payload.Length < 5 + 4 + 2 + 32 + 1) return;
            if (payload[0] != 22 || payload[5] != 1) return;
            var pos = 5 + 4 + 2 + 32; // record hdr + handshake hdr + version + random
            if (pos >= payload.Length) return;
            var sidLen = payload[pos++];
            pos += sidLen;
            if (pos + 2 > payload.Length) return;
            var cipherLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
            pos += 2 + cipherLen;
            if (pos >= payload.Length) return;
            var compLen = payload[pos++];
            pos += compLen;
            if (pos + 2 > payload.Length) return;
            var extTotal = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
            pos += 2;
            var extEnd = Math.Min(payload.Length, pos + extTotal);
            while (pos + 4 <= extEnd)
            {
                var extType = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
                var extLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 2, 2));
                pos += 4;
                if (pos + extLen > payload.Length) return;
                if (extType == 0) // server_name
                {
                    var sni = ParseSni(payload.Slice(pos, extLen));
                    if (sni is not null) details.Add(new PacketField("Tls.ServerName", sni));
                    return;
                }
                pos += extLen;
            }
        }
        catch (Exception)
        {
            // Best-effort hint only.
        }
    }

    private static string? ParseSni(ReadOnlySpan<byte> ext)
    {
        // server_name_list length(2), name_type(1), host_name length(2), host_name
        if (ext.Length < 5) return null;
        var listLen = BinaryPrimitives.ReadUInt16BigEndian(ext[..2]);
        if (listLen + 2 > ext.Length || ext[2] != 0) return null;
        var nameLen = BinaryPrimitives.ReadUInt16BigEndian(ext.Slice(3, 2));
        if (5 + nameLen > ext.Length || nameLen == 0) return null;
        return Encoding.ASCII.GetString(ext.Slice(5, nameLen));
    }

    // ----------------------------------------------------------------- HTTP

    private static readonly string[] HttpMethods = ["GET", "POST", "HEAD", "PUT", "DELETE", "OPTIONS", "PATCH", "TRACE", "CONNECT"];

    private static void TryAddHttpDetails(ReadOnlySpan<byte> payload, List<PacketField> details)
    {
        try
        {
            if (payload.Length < 4) return;
            var text = Encoding.ASCII.GetString(payload[..Math.Min(payload.Length, 4096)]);
            string? method = null;
            foreach (var candidate in HttpMethods)
            {
                if (text.StartsWith(candidate + " ", StringComparison.Ordinal))
                {
                    method = candidate;
                    break;
                }
            }
            var isResponse = text.StartsWith("HTTP/", StringComparison.Ordinal);
            if (method is null && !isResponse) return;
            if (method is not null) details.Add(new PacketField("Http.Method", method));
            if (isResponse) details.Add(new PacketField("Http.Response", FirstLine(text)));
            // Host header (header names are case-insensitive).
            foreach (var line in text.Split("\r\n"))
            {
                if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                {
                    details.Add(new PacketField("Http.Host", line[5..].Trim()));
                    break;
                }
                if (line.Length == 0) break;
            }
        }
        catch (Exception)
        {
            // Best-effort hint only.
        }
    }

    private static string FirstLine(string text)
    {
        var idx = text.IndexOf("\r\n", StringComparison.Ordinal);
        return idx < 0 ? text : text[..idx];
    }
}
