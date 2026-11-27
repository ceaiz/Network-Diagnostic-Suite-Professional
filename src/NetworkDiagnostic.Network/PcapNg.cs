using System.Buffers.Binary;
using System.Net;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Raised when a pcapng stream is malformed or truncated. The reader throws
/// this (and only this) for bad files — never an index/format crash — so the
/// caller can surface one clear "file is corrupt" message.
/// </summary>
public sealed class PcapNgFormatException : Exception
{
    /// <summary>Creates the exception with a description of the corruption.</summary>
    public PcapNgFormatException(string message) : base(message) { }

    /// <summary>Creates the exception with a description and an inner cause.</summary>
    public PcapNgFormatException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Link-type constants and framing conversions shared by the pcapng reader/writer.</summary>
public static class PcapNgLinkTypes
{
    /// <summary>LINKTYPE_NULL (0): DLT_NULL/LOOP family header.</summary>
    public const ushort Null = 0;
    /// <summary>LINKTYPE_ETHERNET (1).</summary>
    public const ushort Ethernet = 1;
    /// <summary>LINKTYPE_RAW (101): bare IP.</summary>
    public const ushort Raw = 101;
    /// <summary>DLT_RAW (12): bare IP, legacy value some drivers emit.</summary>
    public const ushort RawLegacy = 12;
    /// <summary>DLT_LOOP (108): same framing as LINKTYPE_NULL.</summary>
    public const ushort Loop = 108;

    /// <summary>The LINKTYPE a stored packet's framing is written as.</summary>
    public static ushort FromKind(LinkFrameKind kind) => kind switch
    {
        LinkFrameKind.RawIp => Raw,
        LinkFrameKind.NullHeader => Null,
        _ => Ethernet,
    };

    /// <summary>The framing a LINKTYPE value is read back as (unknown types fall back to Ethernet, like the live capture mapping).</summary>
    public static LinkFrameKind ToKind(uint linkType) => linkType switch
    {
        Raw or RawLegacy => LinkFrameKind.RawIp,
        Null or Loop => LinkFrameKind.NullHeader,
        _ => LinkFrameKind.Ethernet,
    };
}

/// <summary>One packet read from a pcapng file: raw bytes, framing, timestamp and on-wire length.</summary>
/// <param name="Data">Captured bytes (may be shorter than <paramref name="OriginalLength"/> when the writer truncated).</param>
/// <param name="Kind">Link framing of <paramref name="Data"/>.</param>
/// <param name="LinkType">The raw LINKTYPE value from the file's interface description.</param>
/// <param name="Timestamp">Capture timestamp (microsecond-or-better resolution as stored; UnixEpoch for simple packet blocks, which carry none).</param>
/// <param name="OriginalLength">On-wire packet length.</param>
public sealed record PcapNgPacket(
    ReadOnlyMemory<byte> Data,
    LinkFrameKind Kind,
    uint LinkType,
    DateTimeOffset Timestamp,
    int OriginalLength);

/// <summary>
/// Writes stored packets (those retaining raw frame bytes) as pcapng
/// (v2.6.0): one Section Header Block, one Interface Description Block per
/// distinct link kind present (created on first use, so mixed-kind buffers
/// keep every packet's framing), and one Enhanced Packet Block per packet
/// with microsecond timestamps. Packets without raw bytes are skipped.
/// </summary>
public static class PcapNgWriter
{
    private const uint SectionHeaderBlock = 0x0A0D0D0A;
    private const uint InterfaceDescriptionBlock = 0x00000001;
    private const uint EnhancedPacketBlock = 0x00000006;
    private const uint ByteOrderMagic = 0x1A2B3C4D;
    private const uint DefaultSnapLen = 65535;

    /// <summary>Writes the packets to <paramref name="stream"/>; returns how many packets were written.</summary>
    public static int Write(Stream stream, IEnumerable<DecodedPacket> packets)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(packets);
        WriteBlock(stream, SectionHeaderBlock, body =>
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body[0..4], ByteOrderMagic);
            BinaryPrimitives.WriteUInt16LittleEndian(body[4..6], 1); // major
            BinaryPrimitives.WriteUInt16LittleEndian(body[6..8], 0); // minor
            BinaryPrimitives.WriteInt64LittleEndian(body[8..16], -1); // section length: unspecified
            return 16;
        });

        var interfaceIds = new Dictionary<LinkFrameKind, uint>();
        var written = 0;
        foreach (var packet in packets)
        {
            if (packet.RawFrame.Length == 0) continue;
            if (!interfaceIds.TryGetValue(packet.LinkKind, out var interfaceId))
            {
                interfaceId = (uint)interfaceIds.Count;
                interfaceIds[packet.LinkKind] = interfaceId;
                var linkType = PcapNgLinkTypes.FromKind(packet.LinkKind);
                WriteBlock(stream, InterfaceDescriptionBlock, body =>
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(body[0..2], linkType);
                    // body[2..4] reserved = 0
                    BinaryPrimitives.WriteUInt32LittleEndian(body[4..8], DefaultSnapLen);
                    // Option if_tsresol (9): one byte, value 6 = 10^-6 s. Padded to 4.
                    BinaryPrimitives.WriteUInt16LittleEndian(body[8..10], 9);
                    BinaryPrimitives.WriteUInt16LittleEndian(body[10..12], 1);
                    body[12] = 6;
                    return 16;
                });
            }

            var data = packet.RawFrame;
            var microseconds = (packet.Timestamp - DateTimeOffset.UnixEpoch).Ticks / 10;
            if (microseconds < 0) microseconds = 0;
            var capturedLength = data.Length;
            var originalLength = Math.Max(packet.Length, capturedLength);
            WriteBlock(stream, EnhancedPacketBlock, body =>
            {
                BinaryPrimitives.WriteUInt32LittleEndian(body[0..4], interfaceId);
                BinaryPrimitives.WriteUInt32LittleEndian(body[4..8], (uint)(microseconds >> 32));
                BinaryPrimitives.WriteUInt32LittleEndian(body[8..12], (uint)(microseconds & 0xFFFFFFFF));
                BinaryPrimitives.WriteUInt32LittleEndian(body[12..16], (uint)capturedLength);
                BinaryPrimitives.WriteUInt32LittleEndian(body[16..20], (uint)originalLength);
                data.Span.CopyTo(body.Slice(20, capturedLength));
                return 20 + capturedLength;
            });
            written++;
        }
        return written;
    }

    /// <summary>Returns the pcapng file contents for the packets as a byte array.</summary>
    public static byte[] ToBytes(IEnumerable<DecodedPacket> packets)
    {
        using var stream = new MemoryStream();
        Write(stream, packets);
        return stream.ToArray();
    }

    /// <summary>
    /// Writes one block: type, total length, body (padded to 32 bits),
    /// trailing total length. <paramref name="fill"/> writes into a scratch
    /// buffer and returns the unpadded body length.
    /// </summary>
    private static void WriteBlock(Stream stream, uint blockType, Func<Span<byte>, int> fill)
    {
        var scratch = new byte[64 + DecodedPacket.MaxRawFrameBytes];
        var bodyLength = fill(scratch);
        var paddedBodyLength = (bodyLength + 3) & ~3;
        var totalLength = 12 + paddedBodyLength;
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..4], blockType);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], (uint)totalLength);
        stream.Write(header);
        stream.Write(scratch, 0, paddedBodyLength);
        Span<byte> trailer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, (uint)totalLength);
        stream.Write(trailer);
    }
}

/// <summary>
/// Reads pcapng files (v2.6.0): Section Header, Interface Description,
/// Enhanced Packet and Simple Packet blocks, in either endianness (per
/// section), skipping unknown block types. Malformed or truncated files
/// throw <see cref="PcapNgFormatException"/> — never any other exception
/// for bad content.
/// </summary>
public static class PcapNgReader
{
    private const uint SectionHeaderBlock = 0x0A0D0D0A;
    private const uint InterfaceDescriptionBlock = 0x00000001;
    private const uint SimplePacketBlock = 0x00000003;
    private const uint EnhancedPacketBlock = 0x00000006;
    private const uint ByteOrderMagic = 0x1A2B3C4D;
    private static readonly byte[] SectionHeaderMagicBytes = [0x0A, 0x0D, 0x0D, 0x0A];

    /// <summary>v2.9.0 (Part C, finding 17): the largest capture file
    /// accepted for an offline open. The reader holds the file in memory;
    /// without a cap a multi-GB file could exhaust the process.</summary>
    public const long MaxFileBytes = 512L << 20; // 512 MB

    /// <summary>Reads all packets from a pcapng stream.</summary>
    /// <exception cref="PcapNgFormatException">The stream is not a well-formed pcapng file.</exception>
    public static IReadOnlyList<PcapNgPacket> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        // Finding 17: one sized read into a single buffer (the old code
        // copied the stream into a MemoryStream and then ToArray()'d it —
        // two full copies), with the size cap enforced while reading so
        // an oversized stream is rejected before it is fully buffered.
        byte[] bytes;
        if (stream.CanSeek)
        {
            if (stream.Length > MaxFileBytes)
                throw new PcapNgFormatException(
                    $"Capture file is too large to open (limit {MaxFileBytes >> 20} MB).");
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        else
        {
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                copy.Write(buffer, 0, read);
                if (copy.Length > MaxFileBytes)
                    throw new PcapNgFormatException(
                        $"Capture file is too large to open (limit {MaxFileBytes >> 20} MB).");
            }
            bytes = copy.ToArray();
        }
        return Parse(bytes);
    }

    /// <summary>
    /// Reads all packets and decodes them through the same
    /// <see cref="PacketDecoder"/> path as live capture (including raw-IP
    /// link types); undecodable packets are skipped, exactly as live.
    /// </summary>
    /// <exception cref="PcapNgFormatException">The stream is not a well-formed pcapng file.</exception>
    public static IReadOnlyList<DecodedPacket> ReadPackets(Stream stream, Func<IPAddress, bool> isLocalAddress)
    {
        ArgumentNullException.ThrowIfNull(isLocalAddress);
        var raw = Read(stream);
        var result = new List<DecodedPacket>(raw.Count);
        foreach (var packet in raw)
        {
            var decoded = PacketDecoder.Decode(packet.Data.Span, packet.Kind, packet.Timestamp, isLocalAddress);
            if (decoded is not null) result.Add(decoded);
        }
        return result;
    }

    private static List<PcapNgPacket> Parse(byte[] bytes)
    {
        if (bytes.Length < 12)
        {
            throw new PcapNgFormatException("file is too short to be pcapng (no section header block)");
        }
        var packets = new List<PcapNgPacket>();
        var interfaces = new List<(uint LinkType, int TsResolPower, bool TsResolIsBinary)>();
        var littleEndian = true;
        var sawSection = false;
        var pos = 0;
        while (pos < bytes.Length)
        {
            if (bytes.Length - pos < 12)
            {
                throw new PcapNgFormatException($"truncated pcapng: {bytes.Length - pos} trailing byte(s) at offset {pos} cannot hold a block");
            }
            // The SHB block type (0x0A0D0D0A) is byte-order symmetric, so it
            // can be recognised before the section's endianness is known;
            // every other block type is read in the current section's order.
            uint blockType;
            if (bytes.AsSpan(pos, 4).SequenceEqual(SectionHeaderMagicBytes))
            {
                littleEndian = DetectEndianness(bytes, pos);
                sawSection = true;
                blockType = SectionHeaderBlock;
            }
            else
            {
                if (!sawSection)
                {
                    throw new PcapNgFormatException("pcapng file does not start with a section header block");
                }
                blockType = ReadU32(bytes, pos, littleEndian);
            }

            var totalLength = ReadU32(bytes, pos + 4, littleEndian);
            if (totalLength < 12 || totalLength % 4 != 0 || totalLength > (uint)(bytes.Length - pos))
            {
                throw new PcapNgFormatException($"invalid pcapng block length {totalLength} at offset {pos} (truncated or corrupt file)");
            }
            var trailing = ReadU32(bytes, pos + (int)totalLength - 4, littleEndian);
            if (trailing != totalLength)
            {
                throw new PcapNgFormatException($"pcapng block at offset {pos} has mismatched leading/trailing lengths ({totalLength} vs {trailing})");
            }
            var body = bytes.AsSpan(pos + 8, (int)totalLength - 12);

            switch (blockType)
            {
                case SectionHeaderBlock:
                    if (body.Length < 16) throw new PcapNgFormatException("section header block is too short");
                    interfaces.Clear();
                    break;
                case InterfaceDescriptionBlock:
                    interfaces.Add(ParseInterface(body, littleEndian));
                    break;
                case EnhancedPacketBlock:
                    packets.Add(ParseEnhancedPacket(body, littleEndian, interfaces, pos));
                    break;
                case SimplePacketBlock:
                    var simple = ParseSimplePacket(body, littleEndian, interfaces, pos);
                    if (simple is not null) packets.Add(simple);
                    break;
                default:
                    // Unknown block types are skipped by design (pcapng extensibility).
                    break;
            }
            pos += (int)totalLength;
        }
        if (!sawSection)
        {
            throw new PcapNgFormatException("pcapng file contains no section header block");
        }
        return packets;
    }

    private static bool DetectEndianness(byte[] bytes, int blockOffset)
    {
        // Byte-order magic sits at body offset 0 (file offset +8). Read as
        // little-endian: the swapped value means the section is big-endian.
        if (bytes.Length - blockOffset < 28)
        {
            throw new PcapNgFormatException("truncated pcapng: section header block is incomplete");
        }
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(blockOffset + 8, 4));
        if (magic == ByteOrderMagic) return true;
        if (magic == 0x4D3C2B1A) return false;
        throw new PcapNgFormatException("section header has an invalid byte-order magic (not a pcapng file)");
    }

    private static (uint LinkType, int TsResolPower, bool TsResolIsBinary) ParseInterface(ReadOnlySpan<byte> body, bool littleEndian)
    {
        if (body.Length < 8) throw new PcapNgFormatException("interface description block is too short");
        var linkType = ReadU16(body, 0, littleEndian);
        var snapLen = ReadU32(body, 4, littleEndian);
        _ = snapLen;
        var tsPower = 6;
        var tsBinary = false;
        var pos = 8;
        while (pos + 4 <= body.Length)
        {
            var code = ReadU16(body, pos, littleEndian);
            var length = ReadU16(body, pos + 2, littleEndian);
            pos += 4;
            if (code == 0) break;
            if (pos + length > body.Length) break;
            if (code == 9 && length >= 1)
            {
                var value = body[pos];
                tsBinary = (value & 0x80) != 0;
                tsPower = value & 0x7F;
            }
            pos += (length + 3) & ~3;
        }
        return (linkType, tsPower, tsBinary);
    }

    private static PcapNgPacket ParseEnhancedPacket(ReadOnlySpan<byte> body, bool littleEndian, List<(uint LinkType, int TsResolPower, bool TsResolIsBinary)> interfaces, int blockOffset)
    {
        if (body.Length < 20) throw new PcapNgFormatException($"enhanced packet block at offset {blockOffset} is too short");
        var interfaceId = ReadU32(body, 0, littleEndian);
        if (interfaceId >= (uint)interfaces.Count)
        {
            throw new PcapNgFormatException($"enhanced packet block at offset {blockOffset} references unknown interface {interfaceId}");
        }
        var tsHigh = ReadU32(body, 4, littleEndian);
        var tsLow = ReadU32(body, 8, littleEndian);
        var capturedLength = ReadU32(body, 12, littleEndian);
        var originalLength = ReadU32(body, 16, littleEndian);
        if (capturedLength > (uint)(body.Length - 20))
        {
            throw new PcapNgFormatException($"enhanced packet block at offset {blockOffset} declares {capturedLength} captured bytes but holds {body.Length - 20} (truncated file)");
        }
        var data = body.Slice(20, (int)capturedLength).ToArray();
        var (linkType, tsPower, tsBinary) = interfaces[(int)interfaceId];
        var units = ((ulong)tsHigh << 32) | tsLow;
        var timestamp = UnitsToTimestamp(units, tsPower, tsBinary);
        return new PcapNgPacket(data, PcapNgLinkTypes.ToKind(linkType), linkType, timestamp, (int)Math.Min(originalLength, int.MaxValue));
    }

    private static PcapNgPacket? ParseSimplePacket(ReadOnlySpan<byte> body, bool littleEndian, List<(uint LinkType, int TsResolPower, bool TsResolIsBinary)> interfaces, int blockOffset)
    {
        if (interfaces.Count == 0) return null; // no interface to attribute it to
        if (body.Length < 4) throw new PcapNgFormatException($"simple packet block at offset {blockOffset} is too short");
        var originalLength = ReadU32(body, 0, littleEndian);
        var available = body.Length - 4;
        var captured = (int)Math.Min(originalLength, (uint)available);
        var data = body.Slice(4, captured).ToArray();
        var (linkType, _, _) = interfaces[0];
        return new PcapNgPacket(data, PcapNgLinkTypes.ToKind(linkType), linkType, DateTimeOffset.UnixEpoch, (int)Math.Min(originalLength, int.MaxValue));
    }

    private static DateTimeOffset UnitsToTimestamp(ulong units, int power, bool isBinary)
    {
        // ticks = units * 10^7 / unitsPerSecond, computed in decimal to stay
        // exact for the common 10^-6 case.
        decimal unitsPerSecond = isBinary
            ? (decimal)Math.Pow(2, power)
            : (decimal)Math.Pow(10, power);
        if (unitsPerSecond <= 0) unitsPerSecond = 1_000_000m;
        var ticks = (decimal)units * 10_000_000m / unitsPerSecond;
        if (ticks > long.MaxValue) return DateTimeOffset.MaxValue;
        return DateTimeOffset.UnixEpoch.AddTicks((long)ticks);
    }

    private static uint ReadU32(ReadOnlySpan<byte> bytes, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset, 4));

    private static uint ReadU32(byte[] bytes, int offset, bool littleEndian) =>
        ReadU32(bytes.AsSpan(), offset, littleEndian);

    private static ushort ReadU16(ReadOnlySpan<byte> bytes, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset, 2));
}
