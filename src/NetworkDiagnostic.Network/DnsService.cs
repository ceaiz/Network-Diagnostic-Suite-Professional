using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>DNS wire-format client for A, AAAA, CNAME, MX, NS, TXT and PTR records over UDP/53.</summary>
public sealed class DnsService : IDnsService
{
    private static readonly Dictionary<string, ushort> TypeCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = 1, ["NS"] = 2, ["CNAME"] = 5, ["PTR"] = 12, ["MX"] = 15, ["TXT"] = 16, ["AAAA"] = 28
    };

    private readonly INetworkInventoryService? _inventory;
    public DnsService(INetworkInventoryService? inventory = null) => _inventory = inventory;

    // ---- Response cache (v1.2.0): successful answers are reused for a short TTL so
    // repeated tool lookups and monitoring probes do not hammer resolvers. ----
    private static readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAt, DnsAnswer Answer)> ResponseCache = new();
    public static int CacheTtlSeconds { get; set; } = 60;
    public static bool CacheEnabled { get; set; } = true;
    public static void ClearCache() => ResponseCache.Clear();
    public static int CacheCount => ResponseCache.Count;

    private static string CacheKey(string name, string recordType, string? resolver) =>
        $"{name.Trim().TrimEnd('.').ToLowerInvariant()}|{recordType.ToUpperInvariant()}|{resolver ?? "system"}";

    public async Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs,
        CancellationToken ct = default, bool useCache = true)
    {
        var key = CacheKey(name, recordType, resolver);
        if (useCache && CacheEnabled && ResponseCache.TryGetValue(key, out var hit) && hit.ExpiresAt > DateTimeOffset.UtcNow)
            return hit.Answer with { ElapsedMs = 0 };

        var answer = await QueryCoreAsync(name, recordType, resolver, timeoutMs, ct);
        if (CacheEnabled && answer.Success)
        {
            ResponseCache[key] = (DateTimeOffset.UtcNow.AddSeconds(CacheTtlSeconds), answer);
            while (ResponseCache.Count > 256)
            {
                var oldest = ResponseCache.MinBy(kv => kv.Value.ExpiresAt);
                ResponseCache.TryRemove(oldest.Key, out _);
            }
        }
        return answer;
    }

    private async Task<DnsAnswer> QueryCoreAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var displayResolver = resolver ?? "System DNS";
        try
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A DNS name is required.");
            if (!TypeCodes.TryGetValue(recordType, out var typeCode)) throw new ArgumentException($"Unsupported record type '{recordType}'.");
            var server = await ResolveServerAsync(resolver, timeoutMs, ct);

            // System resolver path uses the OS stub resolver (handles search domains and caching).
            if (server is null)
            {
                if (typeCode is not (1 or 28))
                    throw new InvalidOperationException("System DNS supports A and AAAA lookups; specify a resolver for other record types.");
                var addresses = await Dns.GetHostAddressesAsync(name.Trim()).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
                var answers = addresses
                    .Where(a => typeCode == 1 ? a.AddressFamily == AddressFamily.InterNetwork : a.AddressFamily == AddressFamily.InterNetworkV6)
                    .Select(a => a.ToString()).ToList();
                return new DnsAnswer(name, recordType, displayResolver, answers.Count > 0, watch.Elapsed.TotalMilliseconds,
                    answers, answers.Count == 0 ? "No records of the requested address family." : null, started);
            }

            var request = BuildRequest(name, typeCode);
            using var timeoutCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            using var udp = new UdpClient(server.AddressFamily);
            await udp.SendAsync(request.AsMemory(), new IPEndPoint(server, 53), timeoutCts.Token);
            var response = await udp.ReceiveAsync(timeoutCts.Token);
            var (parsedAnswers, error) = ParseResponse(request.AsSpan(0, 2).ToArray(), response.Buffer);
            return new DnsAnswer(name, recordType, displayResolver, error is null && parsedAnswers.Count > 0,
                watch.Elapsed.TotalMilliseconds, parsedAnswers, error ?? (parsedAnswers.Count == 0 ? "No answer records returned." : null), started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new DnsAnswer(name, recordType, displayResolver, false, watch.Elapsed.TotalMilliseconds, [], $"DNS timeout after {timeoutMs} ms.", started);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or IOException or TimeoutException or InvalidOperationException)
        {
            return new DnsAnswer(name, recordType, displayResolver, false, watch.Elapsed.TotalMilliseconds, [], ex.Message, started);
        }
    }

    public async Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default)
    {
        var tasks = resolvers.Select(r => QueryAsync(name, "A", r == "System" ? null : r, timeoutMs, ct, useCache: false)).ToArray();
        await Task.WhenAll(tasks);
        return [.. tasks.Select(t => t.Result)];
    }

    public async Task<string?> ReverseLookupAsync(IPAddress address, CancellationToken ct = default)
    {
        try { return (await Dns.GetHostEntryAsync(address).WaitAsync(TimeSpan.FromSeconds(2), ct)).HostName; }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException) { return null; }
    }

    private async Task<IPAddress?> ResolveServerAsync(string? resolver, int timeoutMs, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(resolver) || resolver.Equals("System", StringComparison.OrdinalIgnoreCase))
            return null; // Use the OS stub resolver.
        if (IPAddress.TryParse(resolver, out var ip)) return ip;
        var addresses = await Dns.GetHostAddressesAsync(resolver).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
    }

    internal static byte[] BuildRequest(string name, ushort type)
    {
        using var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)Random.Shared.Next(1, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], 0x0100); // RD flag
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], 1);
        stream.Write(header);
        foreach (var label in name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63) throw new ArgumentException($"Invalid DNS label length in '{name}'.");
            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes);
        }
        stream.WriteByte(0);
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(tail, type);
        BinaryPrimitives.WriteUInt16BigEndian(tail[2..], 1); // IN class
        stream.Write(tail);
        return stream.ToArray();
    }

    internal static (List<string> Answers, string? Error) ParseResponse(byte[] queryId, byte[] data)
    {
        if (data.Length < 12) return ([], "Malformed DNS response (shorter than the 12-byte header).");
        if (data[0] != queryId[0] || data[1] != queryId[1]) return ([], "DNS response ID does not match the query; response discarded.");
        var rcode = data[3] & 0x0F;
        if (rcode != 0)
            return ([], rcode switch
            {
                1 => "DNS server could not interpret the query (FormErr).",
                2 => "DNS server failure (ServFail).",
                3 => "DNS name does not exist (NXDOMAIN).",
                4 => "Record type not implemented by the server (NotImp).",
                5 => "DNS query refused (Refused).",
                _ => $"DNS server returned response code {rcode}."
            });
        var questionCount = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4, 2));
        var answerCount = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6, 2));
        var answers = new List<string>();
        try
        {
            var offset = 12;
            for (var i = 0; i < questionCount; i++) { SkipName(data, ref offset); offset += 4; }
            for (var i = 0; i < answerCount; i++)
            {
                SkipName(data, ref offset);
                if (offset + 10 > data.Length) break;
                var type = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
                offset += 8; // class + ttl
                var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
                offset += 2;
                if (offset + length > data.Length) break;
                switch (type)
                {
                    case 1 when length == 4: answers.Add(new IPAddress(data.AsSpan(offset, 4)).ToString()); break;
                    case 28 when length == 16: answers.Add(new IPAddress(data.AsSpan(offset, 16)).ToString()); break;
                    case 2 or 5 or 12:
                        var p = offset;
                        answers.Add(ReadName(data, ref p));
                        break;
                    case 15 when length >= 3:
                        var pref = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
                        var q = offset + 2;
                        answers.Add($"{pref} {ReadName(data, ref q)}");
                        break;
                    case 16:
                        var parts = new List<byte>();
                        var cursor = offset; var end = offset + length;
                        while (cursor < end)
                        {
                            var n = data[cursor++];
                            if (cursor + n > end) break;
                            parts.AddRange(data[cursor..(cursor + n)]);
                            cursor += n;
                        }
                        answers.Add(Encoding.UTF8.GetString([.. parts]));
                        break;
                }
                offset += length;
            }
            return (answers, null);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return (answers, "Malformed DNS answer section.");
        }
    }

    private static void SkipName(byte[] data, ref int offset)
    {
        ReadName(data, ref offset);
    }

    private static string ReadName(byte[] data, ref int offset)
    {
        var labels = new List<string>();
        var cursor = offset;
        var jumped = false;
        var jumps = 0;
        while (cursor < data.Length)
        {
            var len = data[cursor++];
            if (len == 0) { if (!jumped) offset = cursor; break; }
            if ((len & 0xC0) == 0xC0)
            {
                if (cursor >= data.Length) throw new ArgumentOutOfRangeException(nameof(data));
                var pointer = ((len & 0x3F) << 8) | data[cursor++];
                if (!jumped) offset = cursor;
                cursor = pointer;
                jumped = true;
                if (++jumps > 32) throw new ArgumentOutOfRangeException(nameof(data), "DNS name compression loop detected.");
                continue;
            }
            if (cursor + len > data.Length) throw new ArgumentOutOfRangeException(nameof(data));
            labels.Add(Encoding.ASCII.GetString(data, cursor, len));
            cursor += len;
            if (!jumped) offset = cursor;
        }
        return string.Join('.', labels);
    }
}
