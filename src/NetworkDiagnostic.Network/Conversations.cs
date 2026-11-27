using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Canonical, direction-normalized 5-tuple key for a conversation (v2.6.0):
/// transport protocol plus two endpoints, ordered so that endpoint A is the
/// lexicographically smaller (address, then port) — a packet and its reply
/// produce the same key. <see cref="Protocol"/> is the transport protocol
/// ("TCP", "UDP", "ICMP", "ICMPv6", "ARP", "Other"), taken from the raw
/// frame when the packet retains one, else inferred from the decoded
/// classification.
/// </summary>
/// <param name="Protocol">Transport protocol name.</param>
/// <param name="EndpointA">Address text of the canonical first endpoint.</param>
/// <param name="PortA">Port of endpoint A, when the transport has ports.</param>
/// <param name="EndpointB">Address text of the canonical second endpoint.</param>
/// <param name="PortB">Port of endpoint B, when the transport has ports.</param>
public sealed record ConversationKey(
    string Protocol,
    string EndpointA,
    int? PortA,
    string EndpointB,
    int? PortB)
{
    /// <summary>Builds the canonical key for one packet; true when the packet travels A→B.</summary>
    public static ConversationKey FromPacket(DecodedPacket packet, out bool aToB)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var protocol = TransportName(packet);
        var sourceFirst = CompareEndpoint(packet.SourceAddress, packet.SourcePort, packet.DestinationAddress, packet.DestinationPort) <= 0;
        aToB = sourceFirst;
        return sourceFirst
            ? new ConversationKey(protocol, packet.SourceAddress, packet.SourcePort, packet.DestinationAddress, packet.DestinationPort)
            : new ConversationKey(protocol, packet.DestinationAddress, packet.DestinationPort, packet.SourceAddress, packet.SourcePort);
    }

    /// <summary>True when this packet (source side) is endpoint A of the key.</summary>
    public bool IsAToB(DecodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return string.Equals(packet.SourceAddress, EndpointA, StringComparison.Ordinal) &&
               packet.SourcePort == PortA &&
               string.Equals(packet.DestinationAddress, EndpointB, StringComparison.Ordinal) &&
               packet.DestinationPort == PortB;
    }

    internal static int CompareEndpoint(string addressA, int? portA, string addressB, int? portB)
    {
        var byAddress = string.Compare(addressA, addressB, StringComparison.Ordinal);
        return byAddress != 0 ? byAddress : (portA ?? -1).CompareTo(portB ?? -1);
    }

    private static string TransportName(DecodedPacket packet)
    {
        if (packet.RawFrame.Length > 0)
        {
            var layout = FrameLayoutParser.Parse(packet.RawFrame.Span, packet.LinkKind);
            if (layout is not null)
            {
                if (layout.IsArp) return "ARP";
                return layout.IpProtocol switch
                {
                    6 => "TCP",
                    17 => "UDP",
                    1 => "ICMP",
                    58 => "ICMPv6",
                    _ => "Other",
                };
            }
        }
        return packet.Protocol switch
        {
            TrafficProtocol.Https or TrafficProtocol.Http or TrafficProtocol.DoT or TrafficProtocol.Ssh or TrafficProtocol.Tcp => "TCP",
            TrafficProtocol.Quic or TrafficProtocol.Udp => "UDP",
            TrafficProtocol.Dns => "UDP",
            TrafficProtocol.Icmp => "ICMP",
            TrafficProtocol.IcmpV6 => "ICMPv6",
            TrafficProtocol.Arp => "ARP",
            _ => "Other",
        };
    }

    /// <inheritdoc/>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Protocol} {EndpointA}:{PortA} <-> {EndpointB}:{PortB}");
}

/// <summary>Aggregated statistics for one conversation (both directions).</summary>
/// <param name="Key">Canonical conversation key.</param>
/// <param name="PacketsAtoB">Packets from endpoint A to endpoint B.</param>
/// <param name="PacketsBtoA">Packets from endpoint B to endpoint A.</param>
/// <param name="BytesAtoB">Frame bytes from A to B.</param>
/// <param name="BytesBtoA">Frame bytes from B to A.</param>
/// <param name="FirstSeen">Timestamp of the earliest packet.</param>
/// <param name="LastSeen">Timestamp of the latest packet.</param>
/// <param name="TopProcess">Most frequent attributed process name, or null when none was attributed.</param>
/// <param name="DominantProtocol">Most frequent decoded protocol classification.</param>
/// <param name="DominantAppProtocol">Most frequent parsed application protocol, when any packet parsed.</param>
public sealed record Conversation(
    ConversationKey Key,
    long PacketsAtoB,
    long PacketsBtoA,
    long BytesAtoB,
    long BytesBtoA,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string? TopProcess,
    TrafficProtocol DominantProtocol,
    AppProtocolKind? DominantAppProtocol)
{
    /// <summary>Total packets in both directions.</summary>
    public long TotalPackets => PacketsAtoB + PacketsBtoA;

    /// <summary>Total frame bytes in both directions.</summary>
    public long TotalBytes => BytesAtoB + BytesBtoA;

    /// <summary>Last minus first timestamp (zero for a single-packet conversation).</summary>
    public TimeSpan Duration => LastSeen - FirstSeen;
}

/// <summary>
/// Aggregates a packet sequence (typically a <see cref="PacketRingBuffer"/>
/// snapshot) into conversations. Pure and synchronous; packets are counted
/// in enumeration order for tie-breaking, timestamps use each packet's own
/// capture time. Results are sorted by total bytes descending, then by key.
/// </summary>
public static class ConversationAggregator
{
    /// <summary>Aggregates <paramref name="packets"/> into conversations.</summary>
    public static IReadOnlyList<Conversation> Aggregate(IEnumerable<DecodedPacket> packets)
    {
        ArgumentNullException.ThrowIfNull(packets);
        var builders = new Dictionary<ConversationKey, Builder>();
        var order = new List<ConversationKey>();
        foreach (var packet in packets)
        {
            var key = ConversationKey.FromPacket(packet, out var aToB);
            if (!builders.TryGetValue(key, out var builder))
            {
                builder = new Builder();
                builders[key] = builder;
                order.Add(key);
            }
            builder.Observe(packet, aToB);
        }
        var result = new List<Conversation>(builders.Count);
        foreach (var key in order)
        {
            result.Add(builders[key].Build(key));
        }
        result.Sort(static (a, b) => a.TotalBytes != b.TotalBytes
            ? b.TotalBytes.CompareTo(a.TotalBytes)
            : string.Compare(a.Key.ToString(), b.Key.ToString(), StringComparison.Ordinal));
        return result;
    }

    private sealed class Builder
    {
        private long _packetsAtoB;
        private long _packetsBtoA;
        private long _bytesAtoB;
        private long _bytesBtoA;
        private DateTimeOffset _first = DateTimeOffset.MaxValue;
        private DateTimeOffset _last = DateTimeOffset.MinValue;
        private readonly Dictionary<string, long> _processes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<TrafficProtocol, long> _protocols = [];
        private readonly Dictionary<AppProtocolKind, long> _appProtocols = [];

        public void Observe(DecodedPacket packet, bool aToB)
        {
            if (aToB) { _packetsAtoB++; _bytesAtoB += packet.Length; }
            else { _packetsBtoA++; _bytesBtoA += packet.Length; }
            if (packet.Timestamp < _first) _first = packet.Timestamp;
            if (packet.Timestamp > _last) _last = packet.Timestamp;
            if (!string.IsNullOrWhiteSpace(packet.ProcessName))
            {
                _processes.TryGetValue(packet.ProcessName, out var count);
                _processes[packet.ProcessName] = count + 1;
            }
            _protocols.TryGetValue(packet.Protocol, out var protoCount);
            _protocols[packet.Protocol] = protoCount + 1;
            if (packet.AppInfo is { } app)
            {
                _appProtocols.TryGetValue(app.Kind, out var appCount);
                _appProtocols[app.Kind] = appCount + 1;
            }
        }

        public Conversation Build(ConversationKey key) => new(
            key,
            _packetsAtoB,
            _packetsBtoA,
            _bytesAtoB,
            _bytesBtoA,
            _first == DateTimeOffset.MaxValue ? DateTimeOffset.MinValue : _first,
            _last == DateTimeOffset.MinValue ? DateTimeOffset.MaxValue : _last,
            Mode(_processes),
            Mode(_protocols) ?? TrafficProtocol.Other,
            Mode(_appProtocols));

        private static T? Mode<T>(Dictionary<T, long> counts) where T : struct =>
            counts.Count == 0
                ? null
                : counts.OrderByDescending(static kv => kv.Value)
                    .ThenBy(static kv => kv.Key.ToString(), StringComparer.Ordinal)
                    .First().Key;

        private static string? Mode(Dictionary<string, long> counts) =>
            counts.Count == 0
                ? null
                : counts.OrderByDescending(static kv => kv.Value)
                    .ThenBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .First().Key;
    }
}

/// <summary>
/// One reconstructed stream: the reassembled payload bytes of a conversation
/// in each direction. "Forward" is endpoint A → B of the key, "Reverse" is
/// B → A. Payloads are the transport payload only (no headers).
/// </summary>
/// <param name="Key">The conversation key the stream belongs to.</param>
/// <param name="ForwardPayload">Reassembled A→B payload bytes.</param>
/// <param name="ReversePayload">Reassembled B→A payload bytes.</param>
public sealed record StreamReconstruction(
    ConversationKey Key,
    ReadOnlyMemory<byte> ForwardPayload,
    ReadOnlyMemory<byte> ReversePayload)
{
    /// <summary>A→B payload rendered as text (non-printables escaped as \xNN).</summary>
    public string ForwardText => StreamText.Render(ForwardPayload.Span);

    /// <summary>B→A payload rendered as text (non-printables escaped as \xNN).</summary>
    public string ReverseText => StreamText.Render(ReversePayload.Span);
}

/// <summary>Renders arbitrary payload bytes as printable text for display.</summary>
public static class StreamText
{
    /// <summary>
    /// Renders bytes as text: printable ASCII, CR, LF and TAB pass through;
    /// a backslash is doubled; every other byte becomes <c>\xNN</c>.
    /// </summary>
    public static string Render(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0) return string.Empty;
        var sb = new StringBuilder(payload.Length);
        foreach (var b in payload)
        {
            switch (b)
            {
                case (byte)'\\': sb.Append("\\\\"); break;
                case >= 0x20 and <= 0x7E: sb.Append((char)b); break;
                case (byte)'\r': sb.Append('\r'); break;
                case (byte)'\n': sb.Append('\n'); break;
                case (byte)'\t': sb.Append('\t'); break;
                default: sb.Append(string.Create(CultureInfo.InvariantCulture, $"\\x{b:X2}")); break;
            }
        }
        return sb.ToString();
    }
}

/// <summary>
/// "Follow stream" reconstruction (v2.6.0). TCP: payload segments are ordered
/// by sequence number per direction; retransmissions and overlaps are
/// resolved deterministically (the first-captured copy of each byte wins,
/// segments are considered in capture order for equal sequence numbers).
/// UDP: datagram payloads are concatenated per direction in timestamp order.
/// Packets without retained raw bytes are skipped. Input order should be
/// capture order (oldest first) — e.g. reverse a newest-first buffer snapshot.
/// </summary>
public static class StreamReconstructor
{
    /// <summary>Reconstructs the stream for one conversation key from a packet sequence.</summary>
    public static StreamReconstruction Reconstruct(ConversationKey key, IEnumerable<DecodedPacket> packets)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(packets);
        var matching = new List<DecodedPacket>();
        foreach (var packet in packets)
        {
            if (packet.RawFrame.Length == 0) continue;
            var packetKey = ConversationKey.FromPacket(packet, out _);
            if (packetKey.Equals(key)) matching.Add(packet);
        }
        return ReconstructFromMatching(key, matching);
    }

    /// <summary>Reconstructs every conversation present in the packet sequence.</summary>
    public static IReadOnlyList<StreamReconstruction> ReconstructAll(IEnumerable<DecodedPacket> packets)
    {
        ArgumentNullException.ThrowIfNull(packets);
        var groups = new Dictionary<ConversationKey, List<DecodedPacket>>();
        var order = new List<ConversationKey>();
        foreach (var packet in packets)
        {
            if (packet.RawFrame.Length == 0) continue;
            var key = ConversationKey.FromPacket(packet, out _);
            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
                order.Add(key);
            }
            list.Add(packet);
        }
        var result = new List<StreamReconstruction>(groups.Count);
        foreach (var key in order)
        {
            result.Add(ReconstructFromMatching(key, groups[key]));
        }
        return result;
    }

    private static StreamReconstruction ReconstructFromMatching(ConversationKey key, List<DecodedPacket> matching)
    {
        var isTcp = string.Equals(key.Protocol, "TCP", StringComparison.Ordinal);
        var forwardSegments = new List<(uint Seq, byte[] Data, int Order)>();
        var reverseSegments = new List<(uint Seq, byte[] Data, int Order)>();
        var forwardDatagrams = new List<(DateTimeOffset Ts, byte[] Data, int Order)>();
        var reverseDatagrams = new List<(DateTimeOffset Ts, byte[] Data, int Order)>();

        for (var i = 0; i < matching.Count; i++)
        {
            var packet = matching[i];
            var layout = FrameLayoutParser.Parse(packet.RawFrame.Span, packet.LinkKind);
            if (layout is null || layout.PayloadLength <= 0) continue;
            var payload = layout.Payload(packet.RawFrame.Span).ToArray();
            if (payload.Length == 0) continue;
            var forward = key.IsAToB(packet);
            if (isTcp)
            {
                if (layout.TcpSequence is not { } seq) continue;
                (forward ? forwardSegments : reverseSegments).Add((seq, payload, i));
            }
            else
            {
                (forward ? forwardDatagrams : reverseDatagrams).Add((packet.Timestamp, payload, i));
            }
        }

        return isTcp
            ? new StreamReconstruction(key, Reassemble(forwardSegments), Reassemble(reverseSegments))
            : new StreamReconstruction(key, ConcatDatagrams(forwardDatagrams), ConcatDatagrams(reverseDatagrams));
    }

    /// <summary>v2.9.0 (Part C, finding 9): hard caps for reassembly.
    /// A gap used to be padded with <c>new byte[gap]</c> where the gap is
    /// the raw sequence-space distance — two spoofed segments ~2 GB apart
    /// in one 4-tuple (or a hand-made pcapng opened offline) attempted a
    /// multi-GB zero allocation and could kill the process. Gaps beyond
    /// <see cref="MaxGapBytes"/> are no longer padded: reassembly stops
    /// at the gap (the stream is truncated there, which the Follow Stream
    /// view shows as the end of the captured data), and the total is
    /// capped at <see cref="MaxStreamBytes"/>.</summary>
    public const int MaxGapBytes = 1 << 20;        // 1 MB
    public const int MaxStreamBytes = 16 << 20;    // 16 MB

    private static byte[] Reassemble(List<(uint Seq, byte[] Data, int Order)> segments)
    {
        if (segments.Count == 0) return [];
        // Base sequence: the serially-smallest sequence number (RFC 1982
        // arithmetic relative to the first captured segment).
        var baseSeq = segments[0].Seq;
        foreach (var (seq, _, _) in segments)
        {
            if ((int)(seq - baseSeq) < 0) baseSeq = seq;
        }
        var ordered = segments
            .Select(s => (Offset: (int)(s.Seq - baseSeq), s.Data, s.Order))
            .Where(s => s.Offset >= 0)
            .OrderBy(s => s.Offset)
            .ThenBy(s => s.Order)
            .ToList();

        var assembled = new List<byte>();
        foreach (var (offset, data, _) in ordered)
        {
            if (offset > assembled.Count)
            {
                var gap = offset - assembled.Count;
                if (gap > MaxGapBytes) break; // finding 9: never pad an unbounded gap
                // Gap (missing capture): pad with zeros so offsets stay honest.
                assembled.AddRange(new byte[gap]);
            }
            var skip = assembled.Count - offset;
            if (skip >= data.Length) continue; // fully retransmitted
            var take = Math.Min(data.Length - skip, MaxStreamBytes - assembled.Count);
            if (take <= 0) break;
            assembled.AddRange(data.AsSpan(skip, take).ToArray());
            if (assembled.Count >= MaxStreamBytes) break;
        }
        return [.. assembled];
    }

    private static byte[] ConcatDatagrams(List<(DateTimeOffset Ts, byte[] Data, int Order)> datagrams)
    {
        if (datagrams.Count == 0) return [];
        var ordered = datagrams.OrderBy(d => d.Ts).ThenBy(d => d.Order).ToList();
        var result = new List<byte>();
        foreach (var (_, data, _) in ordered)
        {
            result.AddRange(data);
        }
        return [.. result];
    }
}
