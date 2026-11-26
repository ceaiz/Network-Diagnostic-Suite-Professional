using System.Buffers.Binary;
using System.Globalization;
using System.Net;

namespace NetworkDiagnostic.Network;

/// <summary>
/// One node of a packet dissection tree (v2.6.0): a protocol layer or a
/// single field within it. <see cref="Offset"/>/<see cref="Length"/> locate
/// the node's bytes in the original frame; logical (parsed) values such as
/// application-protocol fields use the payload's offset with length 0.
/// </summary>
/// <param name="Name">Layer or field name, e.g. "Tcp", "Tcp.SourcePort", "Dns.QueryName".</param>
/// <param name="Value">Human-readable value, or null for pure container layers.</param>
/// <param name="Offset">Byte offset in the frame.</param>
/// <param name="Length">Byte length in the frame (0 for logical values).</param>
/// <param name="Children">Child layers/fields, in wire order.</param>
public sealed record DissectionNode(
    string Name,
    string? Value,
    int Offset,
    int Length,
    IReadOnlyList<DissectionNode> Children)
{
    /// <summary>Finds a direct child by name, or null.</summary>
    public DissectionNode? Child(string name) =>
        Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    /// <summary>Depth-first search for the first node with the given name, or null.</summary>
    public DissectionNode? Find(string name)
    {
        if (string.Equals(Name, name, StringComparison.Ordinal)) return this;
        foreach (var child in Children)
        {
            var found = child.Find(name);
            if (found is not null) return found;
        }
        return null;
    }
}

/// <summary>
/// Byte layout of one frame, produced by <see cref="FrameLayoutParser"/>:
/// where the IP header, transport header and payload sit, plus the values
/// stream reconstruction needs. Internal: the public surfaces are the
/// dissection tree, conversations and streams.
/// </summary>
internal sealed class FrameLayout
{
    public required LinkFrameKind EffectiveKind { get; init; }
    public int IpOffset { get; set; }
    public int IpVersion { get; set; }
    public int IpHeaderLength { get; set; }
    public int IpTotalLength { get; set; }
    public byte IpProtocol { get; set; }
    public IPAddress? SourceIp { get; set; }
    public IPAddress? DestinationIp { get; set; }
    public List<(string Name, int Offset, int Length, byte NextHeader)> ExtensionHeaders { get; } = [];
    public int TransportOffset { get; set; } = -1;
    public int TransportHeaderLength { get; set; }
    public int? SourcePort { get; set; }
    public int? DestinationPort { get; set; }
    public uint? TcpSequence { get; set; }
    public int PayloadOffset { get; set; } = -1;
    public int PayloadLength { get; set; }
    public bool IsArp { get; set; }
    public int ArpOffset { get; set; }
    public bool NonFirstFragment { get; set; }

    public bool IsTcp => IpProtocol == 6 && TransportOffset >= 0;
    public bool IsUdp => IpProtocol == 17 && TransportOffset >= 0;
    public ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> frame) =>
        PayloadOffset >= 0 && PayloadLength > 0 ? frame.Slice(PayloadOffset, PayloadLength) : ReadOnlySpan<byte>.Empty;
}

/// <summary>
/// Computes a <see cref="FrameLayout"/> for a frame. This is offset
/// bookkeeping only — classification and field semantics come from
/// <see cref="PacketDecoder"/>, and the raw-IP self-recognition for
/// mislabelled frames is shared with it (<see cref="PacketDecoder.LooksLikeRawIp"/>)
/// so the dissector can never diverge from the decoder on those frames.
/// Never throws; returns null when no IP/ARP payload can be located.
/// </summary>
internal static class FrameLayoutParser
{
    public static FrameLayout? Parse(ReadOnlySpan<byte> frame, LinkFrameKind kind)
    {
        try
        {
            return kind switch
            {
                LinkFrameKind.NullHeader => frame.Length > 4 ? ParseIp(frame, 4, kind) : null,
                LinkFrameKind.RawIp => ParseIp(frame, 0, kind),
                _ => ParseEthernet(frame),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static FrameLayout? ParseEthernet(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 14) return null;
        var etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(12, 2));
        var offset = 14;
        if (etherType == 0x8100)
        {
            if (frame.Length < 18) return null;
            etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(16, 2));
            offset = 18;
        }
        if (etherType == 0x0806)
        {
            return new FrameLayout { EffectiveKind = LinkFrameKind.Ethernet, IsArp = true, ArpOffset = offset, IpOffset = offset };
        }
        if (etherType is 0x0800 or 0x86DD)
        {
            return ParseIp(frame, offset, LinkFrameKind.Ethernet);
        }
        // Mislabelled raw-IP frame: exactly the decoder's fallback rule.
        if (PacketDecoder.LooksLikeRawIp(frame))
        {
            return ParseIp(frame, 0, LinkFrameKind.RawIp);
        }
        return null;
    }

    private static FrameLayout? ParseIp(ReadOnlySpan<byte> frame, int ipOffset, LinkFrameKind kind)
    {
        if (ipOffset >= frame.Length) return null;
        var packet = frame[ipOffset..];
        var version = packet[0] >> 4;
        return version switch
        {
            4 => ParseIPv4(frame, ipOffset, packet, kind),
            6 => ParseIPv6(frame, ipOffset, packet, kind),
            _ => null,
        };
    }

    private static FrameLayout? ParseIPv4(ReadOnlySpan<byte> frame, int ipOffset, ReadOnlySpan<byte> packet, LinkFrameKind kind)
    {
        if (packet.Length < 20) return null;
        var ihl = (packet[0] & 0x0F) * 4;
        if (ihl < 20 || packet.Length < ihl) return null;
        var totalLength = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2, 2));
        var proto = packet[9];
        var src = new IPAddress(packet.Slice(12, 4).ToArray());
        var dst = new IPAddress(packet.Slice(16, 4).ToArray());
        var end = totalLength >= ihl && totalLength <= packet.Length ? ipOffset + totalLength : frame.Length;
        var layout = new FrameLayout
        {
            EffectiveKind = kind,
            IpOffset = ipOffset,
            IpVersion = 4,
            IpHeaderLength = ihl,
            IpTotalLength = totalLength,
            IpProtocol = proto,
            SourceIp = src,
            DestinationIp = dst,
        };
        FillTransport(frame, layout, ipOffset + ihl, end);
        return layout;
    }

    private static FrameLayout? ParseIPv6(ReadOnlySpan<byte> frame, int ipOffset, ReadOnlySpan<byte> packet, LinkFrameKind kind)
    {
        if (packet.Length < 40) return null;
        var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2));
        var nextHeader = packet[6];
        var src = new IPAddress(packet.Slice(8, 16).ToArray());
        var dst = new IPAddress(packet.Slice(24, 16).ToArray());
        var end = payloadLength > 0 && 40 + payloadLength <= packet.Length ? ipOffset + 40 + payloadLength : frame.Length;
        var layout = new FrameLayout
        {
            EffectiveKind = kind,
            IpOffset = ipOffset,
            IpVersion = 6,
            IpHeaderLength = 40,
            IpTotalLength = 40 + payloadLength,
            SourceIp = src,
            DestinationIp = dst,
        };

        // Walk extension headers exactly like the decoder does.
        var cursor = ipOffset + 40;
        var walked = 0;
        while (walked < 8 && nextHeader is 0 or 43 or 44 or 51 or 60)
        {
            walked++;
            if (cursor + 2 > end) break;
            var headerStart = cursor;
            int headerLength;
            byte following;
            if (nextHeader == 44)
            {
                if (cursor + 8 > end) break;
                headerLength = 8;
                following = frame[cursor];
                var fragOffset = (BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(cursor + 2, 2)) >> 3) & 0x1FFF;
                layout.ExtensionHeaders.Add(("Ipv6.FragmentHeader", headerStart, headerLength, following));
                cursor += headerLength;
                if (fragOffset != 0)
                {
                    layout.IpProtocol = nextHeader;
                    return AsNonFirstFragment(layout);
                }
            }
            else if (nextHeader == 51)
            {
                headerLength = (frame[cursor + 1] + 2) * 4;
                if (cursor + headerLength > end) break;
                following = frame[cursor];
                layout.ExtensionHeaders.Add(("Ipv6.AuthenticationHeader", headerStart, headerLength, following));
                cursor += headerLength;
            }
            else
            {
                headerLength = (frame[cursor + 1] + 1) * 8;
                if (cursor + headerLength > end) break;
                following = frame[cursor];
                var name = nextHeader switch
                {
                    0 => "Ipv6.HopByHopOptions",
                    43 => "Ipv6.RoutingHeader",
                    _ => "Ipv6.DestinationOptions",
                };
                layout.ExtensionHeaders.Add((name, headerStart, headerLength, following));
                cursor += headerLength;
            }
            nextHeader = following;
        }
        layout.IpProtocol = nextHeader;
        FillTransport(frame, layout, cursor, end);
        return layout;
    }

    private static FrameLayout AsNonFirstFragment(FrameLayout layout)
    {
        // Non-first fragment: no transport header exists in this packet.
        var clone = new FrameLayout
        {
            EffectiveKind = layout.EffectiveKind,
            IpOffset = layout.IpOffset,
            IpVersion = layout.IpVersion,
            IpHeaderLength = layout.IpHeaderLength,
            IpTotalLength = layout.IpTotalLength,
            IpProtocol = layout.IpProtocol,
            SourceIp = layout.SourceIp,
            DestinationIp = layout.DestinationIp,
            NonFirstFragment = true,
        };
        clone.ExtensionHeaders.AddRange(layout.ExtensionHeaders);
        return clone;
    }

    private static void FillTransport(ReadOnlySpan<byte> frame, FrameLayout layout, int transportOffset, int end)
    {
        if (transportOffset < 0 || transportOffset > end || end > frame.Length) return;
        var available = end - transportOffset;
        switch (layout.IpProtocol)
        {
            case 6 when available >= 20:
                var dataOffset = (frame[transportOffset + 12] >> 4) * 4;
                var headerLength = dataOffset >= 20 ? dataOffset : 20;
                layout.TransportOffset = transportOffset;
                layout.TransportHeaderLength = headerLength;
                layout.SourcePort = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(transportOffset, 2));
                layout.DestinationPort = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(transportOffset + 2, 2));
                layout.TcpSequence = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(transportOffset + 4, 4));
                if (transportOffset + headerLength <= end)
                {
                    layout.PayloadOffset = transportOffset + headerLength;
                    layout.PayloadLength = end - layout.PayloadOffset;
                }
                break;
            case 17 when available >= 8:
                layout.TransportOffset = transportOffset;
                layout.TransportHeaderLength = 8;
                layout.SourcePort = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(transportOffset, 2));
                layout.DestinationPort = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(transportOffset + 2, 2));
                layout.PayloadOffset = transportOffset + 8;
                layout.PayloadLength = available - 8;
                break;
            case 1 or 58 when available >= 1:
                layout.TransportOffset = transportOffset;
                layout.TransportHeaderLength = Math.Min(8, available);
                layout.PayloadOffset = transportOffset + layout.TransportHeaderLength;
                layout.PayloadLength = available - layout.TransportHeaderLength;
                break;
        }
    }
}

/// <summary>
/// Builds a <see cref="DissectionNode"/> tree for a frame (v2.6.0): link
/// layer, IPv4/IPv6 (with extension headers), TCP/UDP/ICMP/ICMPv6/ARP, and
/// the application layer (DNS/HTTP/TLS) where a parser recognises it.
/// Classification is delegated to <see cref="PacketDecoder"/> and payload
/// parsing to <see cref="AppProtocolParser"/>, so a dissection always agrees
/// with the packet list — including for frames whose driver mislabelled the
/// link type. Never throws; returns null when nothing can be dissected.
/// </summary>
public static class PacketDissector
{
    /// <summary>Dissects the raw frame retained on a decoded packet; null when it has none.</summary>
    public static DissectionNode? Dissect(DecodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.RawFrame.Length == 0) return null;
        return Dissect(packet.RawFrame.Span, packet.LinkKind);
    }

    /// <summary>Dissects one raw frame with the given link framing.</summary>
    public static DissectionNode? Dissect(ReadOnlySpan<byte> frame, LinkFrameKind kind)
    {
        try
        {
            if (frame.Length == 0) return null;
            var layout = FrameLayoutParser.Parse(frame, kind);
            var children = new List<DissectionNode>();
            // The link node follows the *effective* framing: a frame the
            // driver mislabelled as Ethernet but that is really raw IP gets
            // no fabricated Ethernet layer.
            var effectiveKind = layout?.EffectiveKind ?? kind;
            if (effectiveKind == LinkFrameKind.Ethernet)
            {
                var linkNode = BuildEthernetNode(frame);
                if (linkNode is not null) children.Add(linkNode);
            }
            else if (effectiveKind == LinkFrameKind.NullHeader)
            {
                children.Add(new DissectionNode("NullHeader", "DLT_NULL family header", 0, Math.Min(4, frame.Length), []));
            }

            if (layout is null)
            {
                if (children.Count == 0) return null;
                return new DissectionNode("Frame", LengthText(frame.Length), 0, frame.Length, children);
            }

            if (layout.IsArp)
            {
                children.Add(BuildArpNode(frame, layout.ArpOffset));
            }
            else if (layout.IpVersion == 4)
            {
                children.Add(BuildIPv4Node(frame, layout));
            }
            else if (layout.IpVersion == 6)
            {
                children.Add(BuildIPv6Node(frame, layout));
            }
            return new DissectionNode("Frame", LengthText(frame.Length), 0, frame.Length, children);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string LengthText(int length) => string.Create(CultureInfo.InvariantCulture, $"{length} bytes");

    private static DissectionNode? BuildEthernetNode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 14) return null;
        var etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(12, 2));
        var fields = new List<DissectionNode>
        {
            new("Ethernet.DestinationMac", FormatMac(frame[..6]), 0, 6, []),
            new("Ethernet.SourceMac", FormatMac(frame.Slice(6, 6)), 6, 6, []),
        };
        if (etherType == 0x8100 && frame.Length >= 18)
        {
            var inner = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(16, 2));
            fields.Add(new DissectionNode("Ethernet.VlanTag", string.Create(CultureInfo.InvariantCulture, $"0x{BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(14, 2)):X4}"), 14, 2, []));
            fields.Add(new DissectionNode("Ethernet.EtherType", string.Create(CultureInfo.InvariantCulture, $"0x{inner:X4}"), 16, 2, []));
        }
        else
        {
            fields.Add(new DissectionNode("Ethernet.EtherType", string.Create(CultureInfo.InvariantCulture, $"0x{etherType:X4}"), 12, 2, []));
        }
        return new DissectionNode("Ethernet", null, 0, fields[^1].Offset + fields[^1].Length, fields);
    }

    private static DissectionNode BuildIPv4Node(ReadOnlySpan<byte> frame, FrameLayout layout)
    {
        var o = layout.IpOffset;
        var packet = frame[o..];
        var flagsFrag = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(6, 2));
        var fields = new List<DissectionNode>
        {
            new("Ip.Version", "4", o, 1, []),
            new("Ip.HeaderLength", layout.IpHeaderLength.ToString(CultureInfo.InvariantCulture), o, 1, []),
            new("Ip.TotalLength", layout.IpTotalLength.ToString(CultureInfo.InvariantCulture), o + 2, 2, []),
            new("Ip.Identification", string.Create(CultureInfo.InvariantCulture, $"0x{BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2)):X4}"), o + 4, 2, []),
            new("Ip.FlagsFragment", string.Create(CultureInfo.InvariantCulture, $"flags=0x{(flagsFrag >> 13) & 0x7:X} fragmentOffset={flagsFrag & 0x1FFF}"), o + 6, 2, []),
            new("Ip.Ttl", packet[8].ToString(CultureInfo.InvariantCulture), o + 8, 1, []),
            new("Ip.Protocol", layout.IpProtocol.ToString(CultureInfo.InvariantCulture), o + 9, 1, []),
            new("Ip.Checksum", string.Create(CultureInfo.InvariantCulture, $"0x{BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(10, 2)):X4}"), o + 10, 2, []),
            new("Ip.SourceAddress", layout.SourceIp?.ToString(), o + 12, 4, []),
            new("Ip.DestinationAddress", layout.DestinationIp?.ToString(), o + 16, 4, []),
        };
        var node = new DissectionNode("Ipv4", null, o, layout.IpHeaderLength, fields);
        return AttachTransport(node, frame, layout);
    }

    private static DissectionNode BuildIPv6Node(ReadOnlySpan<byte> frame, FrameLayout layout)
    {
        var o = layout.IpOffset;
        var packet = frame[o..];
        var fields = new List<DissectionNode>
        {
            new("Ip.Version", "6", o, 4, []),
            new("Ip.PayloadLength", BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2)).ToString(CultureInfo.InvariantCulture), o + 4, 2, []),
            new("Ip.NextHeader", packet[6].ToString(CultureInfo.InvariantCulture), o + 6, 1, []),
            new("Ip.HopLimit", packet[7].ToString(CultureInfo.InvariantCulture), o + 7, 1, []),
            new("Ip.SourceAddress", layout.SourceIp?.ToString(), o + 8, 16, []),
            new("Ip.DestinationAddress", layout.DestinationIp?.ToString(), o + 24, 16, []),
        };
        foreach (var (name, offset, length, next) in layout.ExtensionHeaders)
        {
            fields.Add(new DissectionNode(name, string.Create(CultureInfo.InvariantCulture, $"next={next}"), offset, length, []));
        }
        var node = new DissectionNode("Ipv6", null, o, layout.IpHeaderLength, fields);
        return AttachTransport(node, frame, layout);
    }

    private static DissectionNode AttachTransport(DissectionNode ipNode, ReadOnlySpan<byte> frame, FrameLayout layout)
    {
        if (layout.TransportOffset < 0) return ipNode;
        DissectionNode? transport = layout.IpProtocol switch
        {
            6 => BuildTcpNode(frame, layout),
            17 => BuildUdpNode(frame, layout),
            1 => BuildIcmpNode(frame, layout, "Icmp"),
            58 => BuildIcmpNode(frame, layout, "IcmpV6"),
            _ => null,
        };
        if (transport is null) return ipNode;
        var children = new List<DissectionNode>(ipNode.Children) { transport };
        return ipNode with { Children = children };
    }

    private static DissectionNode BuildTcpNode(ReadOnlySpan<byte> frame, FrameLayout layout)
    {
        var o = layout.TransportOffset;
        var segment = frame[o..];
        var flags = segment[13];
        var fields = new List<DissectionNode>
        {
            new("Tcp.SourcePort", layout.SourcePort?.ToString(CultureInfo.InvariantCulture), o, 2, []),
            new("Tcp.DestinationPort", layout.DestinationPort?.ToString(CultureInfo.InvariantCulture), o + 2, 2, []),
            new("Tcp.Sequence", layout.TcpSequence?.ToString(CultureInfo.InvariantCulture), o + 4, 4, []),
            new("Tcp.Acknowledgment", BinaryPrimitives.ReadUInt32BigEndian(segment.Slice(8, 4)).ToString(CultureInfo.InvariantCulture), o + 8, 4, []),
            new("Tcp.DataOffset", layout.TransportHeaderLength.ToString(CultureInfo.InvariantCulture), o + 12, 1, []),
            new("Tcp.Flags", FormatTcpFlags(flags), o + 13, 1, []),
            new("Tcp.Window", BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(14, 2)).ToString(CultureInfo.InvariantCulture), o + 14, 2, []),
        };
        var node = new DissectionNode("Tcp", null, o, layout.TransportHeaderLength, fields);
        return AttachPayload(node, frame, layout, isTcp: true);
    }

    private static DissectionNode BuildUdpNode(ReadOnlySpan<byte> frame, FrameLayout layout)
    {
        var o = layout.TransportOffset;
        var fields = new List<DissectionNode>
        {
            new("Udp.SourcePort", layout.SourcePort?.ToString(CultureInfo.InvariantCulture), o, 2, []),
            new("Udp.DestinationPort", layout.DestinationPort?.ToString(CultureInfo.InvariantCulture), o + 2, 2, []),
            new("Udp.Length", BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(o + 4, 2)).ToString(CultureInfo.InvariantCulture), o + 4, 2, []),
        };
        var node = new DissectionNode("Udp", null, o, layout.TransportHeaderLength, fields);
        return AttachPayload(node, frame, layout, isTcp: false);
    }

    private static DissectionNode BuildIcmpNode(ReadOnlySpan<byte> frame, FrameLayout layout, string prefix)
    {
        var o = layout.TransportOffset;
        var fields = new List<DissectionNode>
        {
            new($"{prefix}.Type", frame[o].ToString(CultureInfo.InvariantCulture), o, 1, []),
        };
        if (layout.TransportHeaderLength >= 2)
        {
            fields.Add(new DissectionNode($"{prefix}.Code", frame[o + 1].ToString(CultureInfo.InvariantCulture), o + 1, 1, []));
        }
        if (layout.TransportHeaderLength >= 4)
        {
            fields.Add(new DissectionNode($"{prefix}.Checksum", string.Create(CultureInfo.InvariantCulture, $"0x{BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(o + 2, 2)):X4}"), o + 2, 2, []));
        }
        var node = new DissectionNode(prefix, null, o, layout.TransportHeaderLength, fields);
        if (layout.PayloadLength > 0)
        {
            var children = new List<DissectionNode>(fields)
            {
                new("Payload", LengthText(layout.PayloadLength), layout.PayloadOffset, layout.PayloadLength, []),
            };
            node = node with { Children = children };
        }
        return node;
    }

    private static DissectionNode BuildArpNode(ReadOnlySpan<byte> frame, int offset)
    {
        var fields = new List<DissectionNode>();
        var payload = frame[offset..];
        if (payload.Length >= 8)
        {
            fields.Add(new DissectionNode("Arp.HardwareType", BinaryPrimitives.ReadUInt16BigEndian(payload[..2]).ToString(CultureInfo.InvariantCulture), offset, 2, []));
            fields.Add(new DissectionNode("Arp.ProtocolType", string.Create(CultureInfo.InvariantCulture, $"0x{BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2)):X4}"), offset + 2, 2, []));
            var op = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6, 2));
            fields.Add(new DissectionNode("Arp.Operation", op == 1 ? "Request (1)" : op == 2 ? "Reply (2)" : op.ToString(CultureInfo.InvariantCulture), offset + 6, 2, []));
            if (payload.Length >= 28)
            {
                fields.Add(new DissectionNode("Arp.SenderMac", FormatMac(payload.Slice(8, 6)), offset + 8, 6, []));
                fields.Add(new DissectionNode("Arp.SenderIp", new IPAddress(payload.Slice(14, 4).ToArray()).ToString(), offset + 14, 4, []));
                fields.Add(new DissectionNode("Arp.TargetMac", FormatMac(payload.Slice(18, 6)), offset + 18, 6, []));
                fields.Add(new DissectionNode("Arp.TargetIp", new IPAddress(payload.Slice(24, 4).ToArray()).ToString(), offset + 24, 4, []));
            }
        }
        return new DissectionNode("Arp", null, offset, payload.Length, fields);
    }

    private static DissectionNode AttachPayload(DissectionNode transport, ReadOnlySpan<byte> frame, FrameLayout layout, bool isTcp)
    {
        if (layout.PayloadOffset < 0 || layout.PayloadLength <= 0) return transport;
        var payload = layout.Payload(frame);
        var appChildren = new List<DissectionNode>();
        if (layout.SourcePort is { } sport && layout.DestinationPort is { } dport)
        {
            var app = AppProtocolParser.ParseForPorts(isTcp, sport, dport, payload);
            var appNode = app is null ? null : BuildAppNode(app, layout.PayloadOffset);
            if (appNode is not null) appChildren.Add(appNode);
        }
        var payloadNode = new DissectionNode("Payload", LengthText(layout.PayloadLength), layout.PayloadOffset, layout.PayloadLength, appChildren);
        var children = new List<DissectionNode>(transport.Children) { payloadNode };
        return transport with { Children = children };
    }

    private static DissectionNode? BuildAppNode(AppProtocolInfo app, int payloadOffset)
    {
        var fields = new List<DissectionNode>();
        string name;
        switch (app)
        {
            case { Dns: { } dns }:
                name = "Dns";
                fields.Add(new DissectionNode("Dns.TransactionId", string.Create(CultureInfo.InvariantCulture, $"0x{dns.TransactionId:X4}"), payloadOffset, 0, []));
                fields.Add(new DissectionNode("Dns.IsResponse", dns.IsResponse ? "true" : "false", payloadOffset, 0, []));
                if (dns.IsResponse)
                {
                    fields.Add(new DissectionNode("Dns.ResponseCode", dns.ResponseCodeName, payloadOffset, 0, []));
                }
                if (dns.QueryName is not null) fields.Add(new DissectionNode("Dns.QueryName", dns.QueryName, payloadOffset, 0, []));
                if (dns.QueryTypeName is not null) fields.Add(new DissectionNode("Dns.QueryType", dns.QueryTypeName, payloadOffset, 0, []));
                foreach (var answer in dns.Answers)
                {
                    fields.Add(new DissectionNode("Dns.Answer", string.Create(CultureInfo.InvariantCulture, $"{answer.TypeName} {answer.Data}"), payloadOffset, 0, []));
                }
                break;
            case { Http: { } http }:
                name = "Http";
                fields.Add(new DissectionNode("Http.StartLine", http.StatusLine, payloadOffset, 0, []));
                if (http.Method is not null) fields.Add(new DissectionNode("Http.Method", http.Method, payloadOffset, 0, []));
                if (http.RequestUri is not null) fields.Add(new DissectionNode("Http.RequestUri", http.RequestUri, payloadOffset, 0, []));
                if (http.StatusCode is { } code) fields.Add(new DissectionNode("Http.StatusCode", code.ToString(CultureInfo.InvariantCulture), payloadOffset, 0, []));
                if (http.Host is not null) fields.Add(new DissectionNode("Http.Host", http.Host, payloadOffset, 0, []));
                break;
            case { Tls: { } tls }:
                name = "Tls";
                fields.Add(new DissectionNode("Tls.HandshakeType", tls.IsClientHello ? "ClientHello" : "ServerHello", payloadOffset, 0, []));
                fields.Add(new DissectionNode("Tls.LegacyVersion", tls.LegacyVersion, payloadOffset, 0, []));
                if (tls.ServerName is not null) fields.Add(new DissectionNode("Tls.ServerName", tls.ServerName, payloadOffset, 0, []));
                foreach (var version in tls.SupportedVersions)
                {
                    fields.Add(new DissectionNode("Tls.SupportedVersion", version, payloadOffset, 0, []));
                }
                if (tls.SelectedVersion is not null) fields.Add(new DissectionNode("Tls.SelectedVersion", tls.SelectedVersion, payloadOffset, 0, []));
                foreach (var alpn in tls.AlpnProtocols)
                {
                    fields.Add(new DissectionNode("Tls.Alpn", alpn, payloadOffset, 0, []));
                }
                break;
            default:
                return null;
        }
        return new DissectionNode(name, null, payloadOffset, 0, fields);
    }

    private static string FormatMac(ReadOnlySpan<byte> mac) =>
        string.Create(CultureInfo.InvariantCulture, $"{mac[0]:X2}-{mac[1]:X2}-{mac[2]:X2}-{mac[3]:X2}-{mac[4]:X2}-{mac[5]:X2}");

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
