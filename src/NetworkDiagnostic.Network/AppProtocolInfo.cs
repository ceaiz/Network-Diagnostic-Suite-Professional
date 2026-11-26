using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>Which application-layer protocol a payload was parsed as.</summary>
public enum AppProtocolKind
{
    /// <summary>Domain Name System.</summary>
    Dns,
    /// <summary>Hypertext Transfer Protocol.</summary>
    Http,
    /// <summary>Transport Layer Security handshake.</summary>
    Tls,
}

/// <summary>One DNS resource record from the answer section, with a text summary of its data.</summary>
/// <param name="Type">Numeric record type (1 = A, 28 = AAAA, 5 = CNAME, …).</param>
/// <param name="TypeName">Mnemonic record type ("A", "AAAA", "CNAME", …).</param>
/// <param name="Data">Human-readable summary of the record data (address, target name, text, …).</param>
/// <param name="Ttl">Record TTL in seconds.</param>
public sealed record DnsAnswerInfo(ushort Type, string TypeName, string Data, uint Ttl);

/// <summary>A parsed DNS message (query or response).</summary>
/// <param name="TransactionId">DNS transaction identifier.</param>
/// <param name="IsResponse">True when the QR bit is set.</param>
/// <param name="ResponseCode">RCODE field (low 4 bits of the flags word).</param>
/// <param name="ResponseCodeName">Mnemonic RCODE ("NoError", "NXDomain", …).</param>
/// <param name="QueryName">Name of the first question, or null when there is no readable question.</param>
/// <param name="QueryType">Type of the first question, when present.</param>
/// <param name="QueryTypeName">Mnemonic type of the first question, when present.</param>
/// <param name="Answers">Answer-section records (empty for queries and for responses with no answers).</param>
public sealed record DnsInfo(
    ushort TransactionId,
    bool IsResponse,
    int ResponseCode,
    string ResponseCodeName,
    string? QueryName,
    ushort? QueryType,
    string? QueryTypeName,
    IReadOnlyList<DnsAnswerInfo> Answers);

/// <summary>A parsed HTTP request or response head (start line + the headers the inspector surfaces).</summary>
/// <param name="IsResponse">True for a response (status line), false for a request.</param>
/// <param name="Method">Request method ("GET", "POST", …), or null for responses.</param>
/// <param name="RequestUri">Request target, or null for responses.</param>
/// <param name="Host">Value of the Host header, when present.</param>
/// <param name="StatusCode">Response status code, or null for requests.</param>
/// <param name="StatusLine">The full first line, verbatim.</param>
public sealed record HttpInfo(
    bool IsResponse,
    string? Method,
    string? RequestUri,
    string? Host,
    int? StatusCode,
    string StatusLine);

/// <summary>A parsed TLS handshake (ClientHello or ServerHello).</summary>
/// <param name="IsClientHello">True for a ClientHello, false for a ServerHello.</param>
/// <param name="ServerName">SNI host name from the ClientHello, when present.</param>
/// <param name="LegacyVersion">The (legacy) record/handshake version, e.g. "TLS 1.2".</param>
/// <param name="SupportedVersions">ClientHello supported_versions extension values, e.g. ["TLS 1.3", "TLS 1.2"].</param>
/// <param name="SelectedVersion">ServerHello's chosen version (supported_versions when present, else the legacy version).</param>
/// <param name="AlpnProtocols">ALPN protocol names offered (ClientHello) or selected (ServerHello).</param>
public sealed record TlsInfo(
    bool IsClientHello,
    string? ServerName,
    string LegacyVersion,
    IReadOnlyList<string> SupportedVersions,
    string? SelectedVersion,
    IReadOnlyList<string> AlpnProtocols);

/// <summary>
/// Typed application-protocol parse result attached to a <see cref="DecodedPacket"/>
/// (v2.6.0 Phase 1). Exactly one of <see cref="Dns"/>, <see cref="Http"/>, <see cref="Tls"/>
/// is non-null, matching <see cref="Kind"/>. Produced by the span-based parsers in
/// <see cref="AppProtocolParser"/>; they never throw on malformed input.
/// </summary>
/// <param name="Kind">Which parser produced the result.</param>
/// <param name="Dns">DNS details, when <paramref name="Kind"/> is <see cref="AppProtocolKind.Dns"/>.</param>
/// <param name="Http">HTTP details, when <paramref name="Kind"/> is <see cref="AppProtocolKind.Http"/>.</param>
/// <param name="Tls">TLS details, when <paramref name="Kind"/> is <see cref="AppProtocolKind.Tls"/>.</param>
public sealed record AppProtocolInfo(AppProtocolKind Kind, DnsInfo? Dns, HttpInfo? Http, TlsInfo? Tls);

/// <summary>
/// Entry point shared by the packet decoder and the dissector: picks the
/// application parser for a transport payload from its ports, exactly the
/// way <see cref="PacketDecoder"/> classifies traffic (53 → DNS, 443/853 →
/// TLS, 80 → HTTP). Returns null when no parser applies or the payload does
/// not parse. Never throws.
/// </summary>
public static class AppProtocolParser
{
    /// <summary>Parses <paramref name="payload"/> as DNS, TLS or HTTP according to the ports.</summary>
    /// <param name="isTcp">True for a TCP payload (DNS over TCP may carry the 2-byte length prefix).</param>
    /// <param name="sourcePort">Transport source port.</param>
    /// <param name="destinationPort">Transport destination port.</param>
    /// <param name="payload">Transport payload bytes.</param>
    public static AppProtocolInfo? ParseForPorts(bool isTcp, int sourcePort, int destinationPort, ReadOnlySpan<byte> payload)
    {
        try
        {
            if (sourcePort == 53 || destinationPort == 53)
            {
                var dnsPayload = payload;
                if (isTcp && payload.Length >= 2)
                {
                    // RFC 1035 §4.2.2: TCP DNS messages are length-prefixed.
                    var declared = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
                    if (declared == payload.Length - 2) dnsPayload = payload[2..];
                }
                var dns = DnsMessageParser.Parse(dnsPayload);
                return dns is null ? null : new AppProtocolInfo(AppProtocolKind.Dns, dns, null, null);
            }
            if (sourcePort is 443 or 853 || destinationPort is 443 or 853)
            {
                var tls = TlsHandshakeParser.Parse(payload);
                return tls is null ? null : new AppProtocolInfo(AppProtocolKind.Tls, null, null, tls);
            }
            if (sourcePort == 80 || destinationPort == 80)
            {
                var http = HttpMessageParser.Parse(payload);
                return http is null ? null : new AppProtocolInfo(AppProtocolKind.Http, null, http, null);
            }
            return null;
        }
        catch (Exception)
        {
            // Hostile payloads must never fault a caller.
            return null;
        }
    }
}

/// <summary>
/// Span-based DNS message parser. Handles query and response messages,
/// including compressed names in questions and answers (with pointer-loop
/// protection: at most 16 jumps, labels and total name length bounded).
/// Returns null for truncated/malformed input; never throws.
/// </summary>
public static class DnsMessageParser
{
    private const int MaxPointerJumps = 16;
    private const int MaxNameLength = 255;

    /// <summary>Parses one DNS message; null when the header or first question is unreadable.</summary>
    public static DnsInfo? Parse(ReadOnlySpan<byte> payload)
    {
        try
        {
            if (payload.Length < 12) return null;
            var id = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
            var flags = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
            var isResponse = (flags & 0x8000) != 0;
            var rcode = flags & 0x000F;
            var qd = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(4, 2));
            var an = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6, 2));

            string? queryName = null;
            ushort? queryType = null;
            var pos = 12;
            var questionsOk = true;
            for (var i = 0; i < qd; i++)
            {
                var name = ReadName(payload, pos, out var next);
                if (name is null || next + 4 > payload.Length)
                {
                    questionsOk = false;
                    break;
                }
                pos = next + 4;
                if (i == 0)
                {
                    queryName = name;
                    queryType = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(next, 2));
                }
            }
            if (!questionsOk)
            {
                // Header parsed but a question is truncated/corrupt: surface
                // what the header says, with no question or answers.
                return Build(id, isResponse, rcode, null, null, []);
            }

            var answers = new List<DnsAnswerInfo>();
            for (var i = 0; i < an; i++)
            {
                var answer = ReadAnswer(payload, ref pos);
                if (answer is null) break; // truncated tail: keep what parsed cleanly
                answers.Add(answer);
            }
            return Build(id, isResponse, rcode, queryName, queryType, answers);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static DnsInfo Build(ushort id, bool isResponse, int rcode, string? queryName, ushort? queryType, IReadOnlyList<DnsAnswerInfo> answers) =>
        new(id, isResponse, rcode, ResponseCodeName(rcode), queryName, queryType,
            queryType is { } qt ? DnsTypeNames.Name(qt) : null, answers);

    private static DnsAnswerInfo? ReadAnswer(ReadOnlySpan<byte> payload, ref int pos)
    {
        var name = ReadName(payload, pos, out var next);
        if (name is null || next + 10 > payload.Length) return null;
        var type = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(next, 2));
        var ttl = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(next + 4, 4));
        var rdLength = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(next + 8, 2));
        var rdataStart = next + 10;
        if (rdataStart + rdLength > payload.Length) return null;
        var rdata = payload.Slice(rdataStart, rdLength);
        pos = rdataStart + rdLength;
        return new DnsAnswerInfo(type, DnsTypeNames.Name(type), SummarizeRdata(payload, type, rdata, rdataStart), ttl);
    }

    private static string SummarizeRdata(ReadOnlySpan<byte> message, ushort type, ReadOnlySpan<byte> rdata, int rdataOffset)
    {
        switch (type)
        {
            case 1 when rdata.Length == 4: // A
                return new System.Net.IPAddress(rdata).ToString();
            case 28 when rdata.Length == 16: // AAAA
                return new System.Net.IPAddress(rdata).ToString();
            case 5 or 2 or 12: // CNAME / NS / PTR: a (possibly compressed) domain name
                return ReadName(message, rdataOffset, out _) ?? "(invalid name)";
            case 15 when rdata.Length >= 3: // MX: preference + exchange name
                var preference = BinaryPrimitives.ReadUInt16BigEndian(rdata[..2]);
                var exchange = ReadName(message, rdataOffset + 2, out _) ?? "(invalid name)";
                return string.Create(CultureInfo.InvariantCulture, $"{preference} {exchange}");
            case 16: // TXT: sequence of length-prefixed strings
                var parts = new List<string>();
                var p = 0;
                while (p < rdata.Length)
                {
                    var len = rdata[p++];
                    if (p + len > rdata.Length) break;
                    parts.Add(Encoding.UTF8.GetString(rdata.Slice(p, len)));
                    p += len;
                }
                return string.Join(" ", parts);
            case 6: // SOA: mname + rname, then numbers
                var mname = ReadName(message, rdataOffset, out var afterMname) ?? "(invalid name)";
                var rname = ReadName(message, afterMname, out _) ?? "(invalid name)";
                return string.Create(CultureInfo.InvariantCulture, $"{mname} {rname}");
            default:
                return string.Create(CultureInfo.InvariantCulture, $"({rdata.Length} bytes)");
        }
    }

    /// <summary>
    /// Reads a possibly-compressed DNS name at <paramref name="offset"/>.
    /// <paramref name="next"/> receives the offset just past the name in the
    /// original stream (past the first pointer, when compression is used).
    /// Returns null on any malformation, including pointer loops.
    /// </summary>
    internal static string? ReadName(ReadOnlySpan<byte> message, int offset, out int next)
    {
        next = offset;
        var sb = new StringBuilder();
        var pos = offset;
        var jumped = false;
        var jumps = 0;
        while (true)
        {
            if (pos >= message.Length) return null;
            var len = message[pos];
            if (len == 0)
            {
                if (!jumped) next = pos + 1;
                break;
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (pos + 1 >= message.Length) return null;
                var pointer = ((len & 0x3F) << 8) | message[pos + 1];
                if (!jumped) next = pos + 2;
                jumped = true;
                if (++jumps > MaxPointerJumps) return null; // pointer loop
                if (pointer >= message.Length) return null;
                pos = pointer;
                continue;
            }
            if ((len & 0xC0) != 0) return null; // reserved label bits
            pos++;
            if (pos + len > message.Length) return null;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.ASCII.GetString(message.Slice(pos, len)));
            if (sb.Length > MaxNameLength) return null;
            pos += len;
        }
        return sb.Length == 0 ? "." : sb.ToString();
    }

    private static string ResponseCodeName(int rcode) => rcode switch
    {
        0 => "NoError",
        1 => "FormErr",
        2 => "ServFail",
        3 => "NXDomain",
        4 => "NotImp",
        5 => "Refused",
        _ => rcode.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>Shared DNS record-type mnemonics (decoder details and the DNS parser).</summary>
internal static class DnsTypeNames
{
    internal static string Name(ushort type) => type switch
    {
        1 => "A",
        2 => "NS",
        5 => "CNAME",
        6 => "SOA",
        12 => "PTR",
        15 => "MX",
        16 => "TXT",
        28 => "AAAA",
        33 => "SRV",
        65 => "HTTPS",
        _ => type.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// Span-based HTTP head parser: request method/URI/Host and response status
/// line/code. Only the head (up to the blank line, capped at 8 KiB) is
/// examined. Returns null when the payload does not start with a plausible
/// HTTP start line; never throws.
/// </summary>
public static class HttpMessageParser
{
    private const int MaxHeadBytes = 8192;
    private static readonly string[] Methods = ["GET", "POST", "HEAD", "PUT", "DELETE", "OPTIONS", "PATCH", "TRACE", "CONNECT"];

    /// <summary>Parses an HTTP request or response head; null when not HTTP.</summary>
    public static HttpInfo? Parse(ReadOnlySpan<byte> payload)
    {
        try
        {
            if (payload.Length < 4) return null;
            var head = Encoding.ASCII.GetString(payload[..Math.Min(payload.Length, MaxHeadBytes)]);
            var firstLineEnd = head.IndexOf('\n');
            var firstLine = (firstLineEnd < 0 ? head : head[..firstLineEnd]).TrimEnd('\r');
            if (firstLine.Length == 0 || firstLine.Length > 1024) return null;

            string? method = null;
            string? requestUri = null;
            int? statusCode = null;
            var isResponse = false;

            if (firstLine.StartsWith("HTTP/", StringComparison.Ordinal))
            {
                // HTTP/1.1 200 OK — version, space, 3-digit code.
                var space = firstLine.IndexOf(' ');
                if (space < 0 || space + 4 > firstLine.Length) return null;
                if (!int.TryParse(firstLine.AsSpan(space + 1, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code)) return null;
                if (code < 100 || code > 599) return null;
                isResponse = true;
                statusCode = code;
            }
            else
            {
                foreach (var candidate in Methods)
                {
                    if (firstLine.StartsWith(candidate + " ", StringComparison.Ordinal))
                    {
                        method = candidate;
                        break;
                    }
                }
                if (method is null) return null;
                var rest = firstLine.AsSpan(method.Length + 1);
                var space = rest.IndexOf(' ');
                requestUri = (space < 0 ? rest : rest[..space]).ToString();
                if (requestUri.Length == 0) return null;
            }

            string? host = null;
            if (firstLineEnd >= 0)
            {
                foreach (var rawLine in head[(firstLineEnd + 1)..].Split('\n'))
                {
                    var line = rawLine.TrimEnd('\r');
                    if (line.Length == 0) break; // end of headers
                    if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                    {
                        host = line[5..].Trim();
                        break;
                    }
                }
            }
            return new HttpInfo(isResponse, method, requestUri, host, statusCode, firstLine);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Span-based TLS handshake parser: ClientHello (SNI, legacy + supported
/// versions, ALPN) and ServerHello (selected version, ALPN). Expects the
/// payload to start at a TLS record boundary, as it does for the first
/// flight of a connection. Returns null for non-TLS or truncated input;
/// never throws.
/// </summary>
public static class TlsHandshakeParser
{
    /// <summary>Parses a TLS ClientHello or ServerHello; null when neither parses.</summary>
    public static TlsInfo? Parse(ReadOnlySpan<byte> payload)
    {
        try
        {
            // Record: content type(1) = 22 (handshake), version(2), length(2).
            if (payload.Length < 9 || payload[0] != 22) return null;
            var recordLength = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(3, 2));
            var handshake = payload.Slice(5, Math.Min(recordLength, payload.Length - 5));
            if (handshake.Length < 4) return null;
            var handshakeType = handshake[0];
            if (handshakeType is not (1 or 2)) return null; // ClientHello / ServerHello only
            var bodyLength = (handshake[1] << 16) | (handshake[2] << 8) | handshake[3];
            var body = handshake.Slice(4, Math.Min(bodyLength, handshake.Length - 4));
            return handshakeType == 1 ? ParseClientHello(body) : ParseServerHello(body);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static TlsInfo? ParseClientHello(ReadOnlySpan<byte> body)
    {
        // client_version(2), random(32), session_id(1+), cipher_suites(2+),
        // compression_methods(1+), extensions(2+).
        if (body.Length < 2 + 32 + 1) return null;
        var legacyVersion = VersionName(BinaryPrimitives.ReadUInt16BigEndian(body[..2]));
        var pos = 2 + 32;
        var sessionIdLength = body[pos++];
        pos += sessionIdLength;
        if (pos + 2 > body.Length) return null;
        var cipherLength = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(pos, 2));
        pos += 2 + cipherLength;
        if (pos >= body.Length) return null;
        var compressionLength = body[pos++];
        pos += compressionLength;
        if (pos + 2 > body.Length) return new TlsInfo(true, null, legacyVersion, [], null, []);
        var extensionsLength = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(pos, 2));
        pos += 2;
        var extensions = body.Slice(pos, Math.Min(extensionsLength, body.Length - pos));

        string? serverName = null;
        var supportedVersions = new List<string>();
        var alpn = new List<string>();
        var cursor = 0;
        while (cursor + 4 <= extensions.Length)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(extensions.Slice(cursor, 2));
            var length = BinaryPrimitives.ReadUInt16BigEndian(extensions.Slice(cursor + 2, 2));
            cursor += 4;
            if (cursor + length > extensions.Length) break;
            var data = extensions.Slice(cursor, length);
            switch (type)
            {
                case 0: serverName ??= ParseServerName(data); break;
                case 43: ParseSupportedVersions(data, supportedVersions); break;
                case 16: ParseAlpnList(data, alpn); break;
            }
            cursor += length;
        }
        return new TlsInfo(true, serverName, legacyVersion, supportedVersions, null, alpn);
    }

    private static TlsInfo? ParseServerHello(ReadOnlySpan<byte> body)
    {
        // server_version(2), random(32), session_id(1+), cipher_suite(2),
        // compression_method(1), extensions(2+).
        if (body.Length < 2 + 32 + 1 + 2 + 1) return null;
        var legacyVersion = VersionName(BinaryPrimitives.ReadUInt16BigEndian(body[..2]));
        var pos = 2 + 32;
        var sessionIdLength = body[pos++];
        pos += sessionIdLength + 2 + 1;
        string? selectedVersion = null;
        var alpn = new List<string>();
        if (pos + 2 <= body.Length)
        {
            var extensionsLength = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(pos, 2));
            pos += 2;
            var extensions = body.Slice(pos, Math.Min(extensionsLength, body.Length - pos));
            var cursor = 0;
            while (cursor + 4 <= extensions.Length)
            {
                var type = BinaryPrimitives.ReadUInt16BigEndian(extensions.Slice(cursor, 2));
                var length = BinaryPrimitives.ReadUInt16BigEndian(extensions.Slice(cursor + 2, 2));
                cursor += 4;
                if (cursor + length > extensions.Length) break;
                var data = extensions.Slice(cursor, length);
                if (type == 43 && data.Length >= 2)
                {
                    selectedVersion = VersionName(BinaryPrimitives.ReadUInt16BigEndian(data[..2]));
                }
                else if (type == 16)
                {
                    ParseAlpnList(data, alpn);
                }
                cursor += length;
            }
        }
        return new TlsInfo(false, null, legacyVersion, [], selectedVersion ?? legacyVersion, alpn);
    }

    private static string? ParseServerName(ReadOnlySpan<byte> data)
    {
        // server_name_list(2), then entries: name_type(1), host_name(2+).
        if (data.Length < 2) return null;
        var listLength = BinaryPrimitives.ReadUInt16BigEndian(data[..2]);
        var list = data.Slice(2, Math.Min(listLength, data.Length - 2));
        var pos = 0;
        while (pos + 3 <= list.Length)
        {
            var nameType = list[pos];
            var nameLength = BinaryPrimitives.ReadUInt16BigEndian(list.Slice(pos + 1, 2));
            pos += 3;
            if (pos + nameLength > list.Length) return null;
            if (nameType == 0 && nameLength > 0)
            {
                return Encoding.ASCII.GetString(list.Slice(pos, nameLength));
            }
            pos += nameLength;
        }
        return null;
    }

    private static void ParseSupportedVersions(ReadOnlySpan<byte> data, List<string> versions)
    {
        // ClientHello form: list length(1), then 2-byte versions.
        if (data.Length < 1) return;
        var listLength = data[0];
        var pos = 1;
        var end = Math.Min(data.Length, 1 + listLength);
        while (pos + 2 <= end)
        {
            versions.Add(VersionName(BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2))));
            pos += 2;
        }
    }

    private static void ParseAlpnList(ReadOnlySpan<byte> data, List<string> protocols)
    {
        // ProtocolNameList(2), then entries: length(1) + bytes.
        if (data.Length < 2) return;
        var listLength = BinaryPrimitives.ReadUInt16BigEndian(data[..2]);
        var pos = 2;
        var end = Math.Min(data.Length, 2 + listLength);
        while (pos < end)
        {
            var length = data[pos++];
            if (pos + length > end) return;
            protocols.Add(Encoding.ASCII.GetString(data.Slice(pos, length)));
            pos += length;
        }
    }

    internal static string VersionName(ushort version) => version switch
    {
        0x0304 => "TLS 1.3",
        0x0303 => "TLS 1.2",
        0x0302 => "TLS 1.1",
        0x0301 => "TLS 1.0",
        0x0300 => "SSL 3.0",
        _ => string.Create(CultureInfo.InvariantCulture, $"0x{version:X4}"),
    };
}
