using System.Collections.Concurrent;
using System.Net;

namespace NetworkDiagnostic.Network;

/// <summary>One per-second throughput bucket.</summary>
/// <param name="Timestamp">Bucket start (whole second).</param>
/// <param name="InBytes">Inbound bytes in that second.</param>
/// <param name="OutBytes">Outbound bytes in that second.</param>
public sealed record ThroughputBucket(DateTimeOffset Timestamp, long InBytes, long OutBytes);

/// <summary>Aggregated traffic for one process.</summary>
/// <param name="ProcessName">Process name; "Unknown" when unattributed.</param>
/// <param name="InBytes">Inbound bytes.</param>
/// <param name="OutBytes">Outbound bytes.</param>
/// <param name="Packets">Packet count.</param>
public sealed record ProcessTrafficRow(string ProcessName, long InBytes, long OutBytes, long Packets)
{
    /// <summary>Total bytes in both directions.</summary>
    public long TotalBytes => InBytes + OutBytes;
}

/// <summary>Aggregated traffic for one protocol.</summary>
/// <param name="Protocol">The protocol.</param>
/// <param name="Bytes">Total bytes.</param>
/// <param name="Packets">Packet count.</param>
public sealed record ProtocolShareRow(TrafficProtocol Protocol, long Bytes, long Packets);

/// <summary>Aggregated traffic for one remote destination.</summary>
/// <param name="DestinationAddress">Remote address as text.</param>
/// <param name="Ip">Parsed remote IP, when the remote side was an IP endpoint.</param>
/// <param name="Bytes">Total bytes in both directions.</param>
/// <param name="Packets">Packet count.</param>
public sealed record DestinationRow(string DestinationAddress, IPAddress? Ip, long Bytes, long Packets);

/// <summary>A destination row enriched with GeoIP and reverse-DNS data.</summary>
/// <param name="Destination">The original row.</param>
/// <param name="GeoIp">GeoIP info, or null when unavailable/private.</param>
/// <param name="HostName">Reverse-DNS host name, or null when unresolvable.</param>
public sealed record EnrichedDestination(DestinationRow Destination, LocalGeoIpInfo? GeoIp, string? HostName);

/// <summary>
/// Thread-safe, synchronous traffic aggregator. All state is guarded by one
/// lock; <see cref="Observe"/> is O(1) dictionary updates and never performs
/// IO, DNS or GeoIP work. Enrichment lives in <see cref="DestinationEnricher"/>.
/// "Remote destination" for <see cref="TopDestinations"/> is the non-local
/// side of the packet: the destination when outbound, the source when inbound.
/// The clock is injectable for tests via the constructor.
/// </summary>
public sealed class TrafficAggregator
{
    /// <summary>Bucket name for packets with no process attribution.</summary>
    public const string UnknownProcess = "Unknown";

    /// <summary>Per-second buckets are retained for this many seconds (the
    /// largest window <see cref="ThroughputSeries"/> can serve); older buckets
    /// are pruned as new packets arrive so a long capture cannot grow the
    /// dictionary without bound (v2.5 audit fix).</summary>
    private const int PerSecondRetentionSeconds = 3600;

    /// <summary>v2.9.0 (Part C, finding 6): caps for the per-destination
    /// and per-process maps. The v2.5 fix pruned only the per-second map;
    /// these two gained an entry for every distinct remote address /
    /// process name for the LIFE of a capture (scan- or P2P-heavy traffic
    /// grows them indefinitely, and every 1 s chart tick fully sorts
    /// them). At the cap, the smallest-traffic entries are evicted —
    /// the same policy the DNS cache uses. The top-N reads the charts
    /// make are unaffected in practice: an evicted entry had less
    /// traffic than everything kept.</summary>
    public const int MaxDestinations = 4096;
    public const int MaxProcesses = 1024;

    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<long, (long In, long Out)> _perSecond = [];
    private long _latestSecond = long.MinValue;
    private readonly Dictionary<string, (long In, long Out, long Packets)> _perProcess = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TrafficProtocol, (long Bytes, long Packets)> _perProtocol = [];
    private readonly Dictionary<string, (IPAddress? Ip, long Bytes, long Packets)> _perDestination = new(StringComparer.Ordinal);

    /// <summary>Creates an aggregator; <paramref name="clock"/> defaults to UTC now.</summary>
    public TrafficAggregator(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Records one packet. <paramref name="processName"/> may be null (→ "Unknown").</summary>
    public void Observe(DecodedPacket packet, string? processName)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var name = string.IsNullOrWhiteSpace(processName) ? UnknownProcess : processName;
        var second = packet.Timestamp.ToUnixTimeSeconds();

        lock (_gate)
        {
            if (second > _latestSecond)
            {
                _latestSecond = second;
                if (_perSecond.Count > PerSecondRetentionSeconds)
                {
                    var cutoff = _latestSecond - PerSecondRetentionSeconds;
                    var stale = new List<long>();
                    foreach (var key in _perSecond.Keys)
                    {
                        if (key < cutoff) stale.Add(key);
                    }
                    foreach (var key in stale) _perSecond.Remove(key);
                }
            }

            _perSecond.TryGetValue(second, out var bucket);
            if (packet.IsOutbound) bucket.Out += packet.Length;
            else bucket.In += packet.Length;
            _perSecond[second] = bucket;

            _perProcess.TryGetValue(name, out var proc);
            if (packet.IsOutbound) proc.Out += packet.Length;
            else proc.In += packet.Length;
            proc.Packets++;
            _perProcess[name] = proc;
            if (_perProcess.Count > MaxProcesses) PruneProcesses();

            _perProtocol.TryGetValue(packet.Protocol, out var proto);
            proto.Bytes += packet.Length;
            proto.Packets++;
            _perProtocol[packet.Protocol] = proto;

            var remoteAddress = packet.IsOutbound ? packet.DestinationAddress : packet.SourceAddress;
            var remoteIp = packet.IsOutbound ? packet.DestinationIp : packet.SourceIp;
            _perDestination.TryGetValue(remoteAddress, out var dest);
            dest.Ip ??= remoteIp;
            dest.Bytes += packet.Length;
            dest.Packets++;
            _perDestination[remoteAddress] = dest;
            if (_perDestination.Count > MaxDestinations) PruneDestinations();
        }
    }

    /// <summary>Evicts the smallest-byte half of the destination map
    /// (finding 6). Called under <see cref="_gate"/> when the cap is
    /// exceeded; halving keeps the amortized cost negligible.</summary>
    private void PruneDestinations()
    {
        var ordered = _perDestination.OrderBy(kv => kv.Value.Bytes).ToList();
        var remove = ordered.Count - MaxDestinations / 2;
        for (var i = 0; i < remove; i++) _perDestination.Remove(ordered[i].Key);
    }

    /// <summary>Evicts the smallest-traffic half of the process map
    /// (finding 6). Called under <see cref="_gate"/>.</summary>
    private void PruneProcesses()
    {
        var ordered = _perProcess.OrderBy(kv => kv.Value.In + kv.Value.Out).ToList();
        var remove = ordered.Count - MaxProcesses / 2;
        for (var i = 0; i < remove; i++) _perProcess.Remove(ordered[i].Key);
    }

    /// <summary>
    /// Per-second throughput for the last <paramref name="seconds"/> seconds
    /// ending at the (injectable) clock's current second, oldest→newest, zero-filled.
    /// </summary>
    public IReadOnlyList<ThroughputBucket> ThroughputSeries(int seconds)
    {
        var count = Math.Clamp(seconds, 1, 3600);
        var nowSecond = _clock().ToUnixTimeSeconds();
        var result = new ThroughputBucket[count];
        lock (_gate)
        {
            for (var i = 0; i < count; i++)
            {
                var second = nowSecond - (count - 1 - i);
                _perSecond.TryGetValue(second, out var bucket);
                result[i] = new ThroughputBucket(DateTimeOffset.FromUnixTimeSeconds(second), bucket.In, bucket.Out);
            }
        }
        return result;
    }

    /// <summary>Per-process totals, sorted descending by total bytes.</summary>
    public IReadOnlyList<ProcessTrafficRow> ProcessTraffic()
    {
        lock (_gate)
        {
            var rows = new List<ProcessTrafficRow>(_perProcess.Count);
            foreach (var (name, v) in _perProcess)
            {
                rows.Add(new ProcessTrafficRow(name, v.In, v.Out, v.Packets));
            }
            rows.Sort(static (a, b) => b.TotalBytes != a.TotalBytes
                ? b.TotalBytes.CompareTo(a.TotalBytes)
                : string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase));
            return rows;
        }
    }

    /// <summary>Per-protocol totals, sorted descending by bytes.</summary>
    public IReadOnlyList<ProtocolShareRow> ProtocolShare()
    {
        lock (_gate)
        {
            var rows = new List<ProtocolShareRow>(_perProtocol.Count);
            foreach (var (proto, v) in _perProtocol)
            {
                rows.Add(new ProtocolShareRow(proto, v.Bytes, v.Packets));
            }
            rows.Sort(static (a, b) => b.Bytes != a.Bytes ? b.Bytes.CompareTo(a.Bytes) : a.Protocol.CompareTo(b.Protocol));
            return rows;
        }
    }

    /// <summary>Top remote destinations by bytes, descending. Synchronous; no DNS/GeoIP.</summary>
    public IReadOnlyList<DestinationRow> TopDestinations(int count)
    {
        var take = Math.Clamp(count, 0, 10_000);
        lock (_gate)
        {
            var rows = new List<DestinationRow>(_perDestination.Count);
            foreach (var (address, v) in _perDestination)
            {
                rows.Add(new DestinationRow(address, v.Ip, v.Bytes, v.Packets));
            }
            rows.Sort(static (a, b) => b.Bytes != a.Bytes
                ? b.Bytes.CompareTo(a.Bytes)
                : string.Compare(a.DestinationAddress, b.DestinationAddress, StringComparison.Ordinal));
            if (rows.Count > take) rows.RemoveRange(take, rows.Count - take);
            return rows;
        }
    }

    /// <summary>Clears all aggregated state.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _perSecond.Clear();
            _latestSecond = long.MinValue;
            _perProcess.Clear();
            _perProtocol.Clear();
            _perDestination.Clear();
        }
    }
}

/// <summary>
/// Enriches destination rows for display: GeoIP is a synchronous local
/// lookup; reverse DNS is asynchronous with an internal cache and a 2 s
/// timeout, and every failure resolves to null (never throws).
/// </summary>
public sealed class DestinationEnricher
{
    /// <summary>Upper bound for the reverse-DNS cache. When the cap is hit the
    /// cache is cleared (lookups are idempotent and cheap to redo) so a long
    /// capture over many destinations cannot grow it without bound (v2.5 audit fix).</summary>
    private const int DnsCacheCapacity = 4096;

    private readonly LocalGeoIpDatabase? _geoIp;
    private readonly Func<IPAddress, CancellationToken, Task<string?>>? _reverseDnsOverride;
    private readonly ConcurrentDictionary<string, string?> _dnsCache = new(StringComparer.Ordinal);

    /// <summary>Creates an enricher; both dependencies are optional.</summary>
    public DestinationEnricher(LocalGeoIpDatabase? geoIp = null, Func<IPAddress, CancellationToken, Task<string?>>? reverseDns = null)
    {
        _geoIp = geoIp;
        _reverseDnsOverride = reverseDns;
    }

    /// <summary>Enriches one destination row.</summary>
    public async Task<EnrichedDestination> EnrichAsync(DestinationRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        var geo = row.Ip is not null && _geoIp is not null ? _geoIp.Lookup(row.Ip) : null;
        string? host = null;
        if (row.Ip is not null && !LocalGeoIpDatabase.IsPrivateOrReserved(row.Ip))
        {
            host = await ReverseLookupAsync(row.Ip, ct).ConfigureAwait(false);
        }
        return new EnrichedDestination(row, geo, host);
    }

    private async Task<string?> ReverseLookupAsync(IPAddress ip, CancellationToken ct)
    {
        var key = ip.ToString();
        if (_dnsCache.TryGetValue(key, out var cached)) return cached;
        string? result = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            if (_reverseDnsOverride is not null)
            {
                result = await _reverseDnsOverride(ip, timeout.Token).ConfigureAwait(false);
            }
            else
            {
                var entry = await System.Net.Dns.GetHostEntryAsync(ip.ToString(), timeout.Token).ConfigureAwait(false);
                result = entry.HostName;
                // GetHostEntry returns the IP text itself when there is no PTR record.
                if (string.Equals(result, key, StringComparison.OrdinalIgnoreCase)) result = null;
            }
        }
        catch (Exception)
        {
            result = null;
        }
        if (_dnsCache.Count >= DnsCacheCapacity) _dnsCache.Clear();
        _dnsCache[key] = result;
        return result;
    }
}
