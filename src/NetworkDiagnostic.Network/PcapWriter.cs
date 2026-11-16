using System.Buffers.Binary;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Minimal libpcap file writer (v2.0.0): the classic PCAP format — a 24-byte
/// global header followed by one 16-byte record header + payload per packet.
/// All multi-byte fields are written in the host order declared by the magic
/// number; this writer emits the little-endian variant (magic bytes
/// <c>d4 c3 b2 a1</c> on disk, value 0xa1b2c3d4 read little-endian), which
/// Wireshark/tcpdump read on any platform. Pure stream I/O — no capture
/// backend — so the exact bytes are unit-testable.
/// </summary>
public sealed class PcapWriter : IDisposable
{
    /// <summary>PCAP magic number (microsecond-resolution timestamps).</summary>
    public const uint Magic = 0xa1b2c3d4;
    /// <summary>Format major version written by this writer.</summary>
    public const ushort VersionMajor = 2;
    /// <summary>Format minor version written by this writer.</summary>
    public const ushort VersionMinor = 4;
    /// <summary>LINKTYPE_RAW (101): packets start directly with an IP header.</summary>
    public const uint LinkTypeRaw = 101;
    /// <summary>LINKTYPE_ETHERNET (1): packets start with a 14-byte Ethernet header.</summary>
    public const uint LinkTypeEthernet = 1;
    /// <summary>Default snapshot length: large enough for a full unfragmented frame.</summary>
    public const uint DefaultSnapLen = 65535;
    /// <summary>Size of the PCAP global header, in bytes.</summary>
    public const int GlobalHeaderLength = 24;
    /// <summary>Size of one PCAP per-packet record header, in bytes.</summary>
    public const int RecordHeaderLength = 16;

    private readonly Stream _stream;
    private readonly uint _snapLen;
    private readonly bool _leaveOpen;
    private bool _headerWritten;
    private bool _disposed;

    /// <summary>
    /// Creates a writer over <paramref name="stream"/> and immediately writes the
    /// global header. <paramref name="linkType"/> is a LINKTYPE_* value
    /// (<see cref="LinkTypeRaw"/> for raw-socket IP packets,
    /// <see cref="LinkTypeEthernet"/> for SharpPcap frames).
    /// </summary>
    public PcapWriter(Stream stream, uint linkType = LinkTypeRaw, uint snapLen = DefaultSnapLen, bool leaveOpen = false)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        LinkType = linkType;
        _snapLen = snapLen == 0 ? DefaultSnapLen : snapLen;
        _leaveOpen = leaveOpen;
        WriteGlobalHeader();
    }

    /// <summary>The LINKTYPE value declared in the global header.</summary>
    public uint LinkType { get; }

    /// <summary>Number of packet records written so far.</summary>
    public int PacketsWritten { get; private set; }

    /// <summary>Total bytes written so far, global header included.</summary>
    public long BytesWritten { get; private set; }

    /// <summary>
    /// Builds the 24-byte global header exactly as the constructor writes it —
    /// exposed so tests (and callers pre-sizing buffers) can verify the layout
    /// without a writer instance.
    /// </summary>
    public static byte[] BuildGlobalHeader(uint linkType = LinkTypeRaw, uint snapLen = DefaultSnapLen)
    {
        var header = new byte[GlobalHeaderLength];
        var span = header.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..6], VersionMajor);
        BinaryPrimitives.WriteUInt16LittleEndian(span[6..8], VersionMinor);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..12], 0);   // thiszone (GMT offset) — always 0
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..16], 0); // sigfigs — always 0
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..20], snapLen == 0 ? DefaultSnapLen : snapLen);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..24], linkType);
        return header;
    }

    /// <summary>
    /// Writes one packet record. Payloads longer than the snaplen are truncated:
    /// <c>incl_len</c> records the stored length while <c>orig_len</c> keeps the
    /// true on-wire length, exactly as libpcap expects.
    /// </summary>
    public void WritePacket(ReadOnlySpan<byte> data, DateTimeOffset timestamp, int originalLength = -1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var wireLength = originalLength >= 0 ? originalLength : data.Length;
        var included = (int)Math.Min((long)data.Length, _snapLen);

        Span<byte> header = stackalloc byte[RecordHeaderLength];
        var unix = timestamp.ToUnixTimeSeconds();
        var micros = timestamp.Microsecond + (long)timestamp.Millisecond * 1000;
        // ToUnixTimeSeconds floors toward negative infinity only for post-epoch
        // values in practice; capture timestamps are always post-epoch.
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..4], (uint)unix);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], (uint)micros);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..12], (uint)included);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..16], (uint)wireLength);
        _stream.Write(header);
        _stream.Write(data[..included]);
        PacketsWritten++;
        BytesWritten += RecordHeaderLength + included;
    }

    /// <summary>Convenience overload stamping the packet with the current UTC time.</summary>
    public void WritePacket(ReadOnlySpan<byte> data) => WritePacket(data, DateTimeOffset.UtcNow);

    /// <summary>Flushes the underlying stream.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stream.Flush();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Flush();
        if (!_leaveOpen) _stream.Dispose();
    }

    private void WriteGlobalHeader()
    {
        if (_headerWritten) return;
        var header = BuildGlobalHeader(LinkType, _snapLen);
        _stream.Write(header, 0, header.Length);
        BytesWritten += header.Length;
        _headerWritten = true;
    }
}
