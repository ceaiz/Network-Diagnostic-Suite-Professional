using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NetworkDiagnostic.Network;

/// <summary>One row of an OS TCP/UDP connection table.</summary>
/// <param name="IsTcp">True for a TCP row, false for UDP.</param>
/// <param name="LocalAddress">Local endpoint address.</param>
/// <param name="LocalPort">Local endpoint port (host byte order).</param>
/// <param name="RemoteAddress">Remote endpoint address; 0.0.0.0/:: for UDP listeners.</param>
/// <param name="RemotePort">Remote endpoint port; 0 for UDP.</param>
/// <param name="ProcessId">Owning process id.</param>
public sealed record ConnectionRow(
    bool IsTcp, IPAddress LocalAddress, int LocalPort, IPAddress RemoteAddress, int RemotePort, int ProcessId);

/// <summary>Immutable snapshot of connection-table rows used for attribution.</summary>
public sealed class ConnectionTableSnapshot
{
    /// <summary>Creates a snapshot over the given rows.</summary>
    public ConnectionTableSnapshot(IReadOnlyList<ConnectionRow> rows)
    {
        Rows = rows ?? throw new ArgumentNullException(nameof(rows));
    }

    /// <summary>An empty snapshot that matches nothing.</summary>
    public static ConnectionTableSnapshot Empty { get; } = new([]);

    /// <summary>The rows in this snapshot.</summary>
    public IReadOnlyList<ConnectionRow> Rows { get; }
}

/// <summary>
/// Pure process-attribution matcher.
/// Direction logic: a packet's LOCAL endpoint is its source when
/// <see cref="DecodedPacket.IsOutbound"/> is true, otherwise its destination;
/// the other endpoint is the remote side.
/// TCP: exact 4-tuple (local+remote) match first, then local-endpoint-only
/// (covers short-lived connections whose remote side already changed/vanished).
/// UDP: local-endpoint match only — UDP rows carry no remote endpoint.
/// </summary>
public static class ProcessAttributionMatcher
{
    /// <summary>Returns the owning PID for a packet, or null when nothing matches.</summary>
    public static int? Match(DecodedPacket packet, ConnectionTableSnapshot table)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(table);
        if (packet.SourceIp is null || packet.DestinationIp is null) return null;
        if (packet.SourcePort is null || packet.DestinationPort is null) return null;

        var localIp = packet.IsOutbound ? packet.SourceIp : packet.DestinationIp;
        var localPort = packet.IsOutbound ? packet.SourcePort.Value : packet.DestinationPort.Value;
        var remoteIp = packet.IsOutbound ? packet.DestinationIp : packet.SourceIp;
        var remotePort = packet.IsOutbound ? packet.DestinationPort.Value : packet.SourcePort.Value;

        int? localOnlyTcp = null;
        int? udpMatch = null;
        foreach (var row in table.Rows)
        {
            if (row.IsTcp)
            {
                if (row.LocalPort != localPort || !LocalAddressMatches(row.LocalAddress, localIp)) continue;
                if (row.RemotePort == remotePort && row.RemoteAddress.Equals(remoteIp))
                {
                    return row.ProcessId; // exact 4-tuple wins immediately
                }
                localOnlyTcp ??= row.ProcessId;
            }
            else if (udpMatch is null && row.LocalPort == localPort && LocalAddressMatches(row.LocalAddress, localIp))
            {
                udpMatch = row.ProcessId;
            }
        }

        // UDP-ish protocols prefer the UDP table; everything else prefers TCP local-only.
        var isUdpProtocol = packet.Protocol is TrafficProtocol.Udp or TrafficProtocol.Quic;
        if (isUdpProtocol) return udpMatch ?? localOnlyTcp;
        return localOnlyTcp ?? udpMatch;
    }

    /// <summary>
    /// A row's local address matches the packet's local address exactly, or
    /// the row is a wildcard listener (0.0.0.0 / ::): listener rows are
    /// recorded with the wildcard address but own the endpoint on every
    /// local address of that family. Before v2.7.0 such rows never matched,
    /// so traffic to/from wildcard-bound UDP listeners (DNS forwarders,
    /// mDNS, game/VoIP sockets) was never attributed. Families never mix.
    /// </summary>
    private static bool LocalAddressMatches(IPAddress rowAddress, IPAddress packetLocal) =>
        rowAddress.Equals(packetLocal) ||
        (rowAddress.Equals(IPAddress.Any) && packetLocal.AddressFamily == AddressFamily.InterNetwork) ||
        (rowAddress.Equals(IPAddress.IPv6Any) && packetLocal.AddressFamily == AddressFamily.InterNetworkV6);
}

/// <summary>Honest classification of a packet's process attribution (v2.7.0).</summary>
public enum AttributionKind
{
    /// <summary>A real process was identified.</summary>
    Attributed,
    /// <summary>The kernel/system owns the endpoint (PID 0 or PID 4).</summary>
    System,
    /// <summary>Attribution ran but no owner is known for this packet.</summary>
    Unknown,
    /// <summary>Attribution cannot run here (service not started, or the
    /// platform has no owner tables — e.g. non-Windows).</summary>
    Unavailable,
}

/// <summary>The outcome of attributing one packet: every packet gets one,
/// so no packet ever disappears for lack of attribution.</summary>
/// <param name="Kind">The classification.</param>
/// <param name="ProcessId">Owning PID for Attributed/System; 0 otherwise.</param>
/// <param name="ProcessName">Resolved process name; "System" for System;
/// null when an attributed process's name could not be resolved (it exited).</param>
public sealed record AttributionResult(AttributionKind Kind, int ProcessId, string? ProcessName)
{
    /// <summary>The label to display for this packet: the process name, a
    /// "PID n" fallback for an exited attributed process, or the honest
    /// System / Unknown / Unavailable classification label.</summary>
    public string DisplayName => Kind switch
    {
        AttributionKind.System => ProcessAttributionService.SystemProcessName,
        AttributionKind.Unavailable => ProcessAttributionService.UnavailableProcessName,
        AttributionKind.Unknown => TrafficAggregator.UnknownProcess,
        _ => ProcessName ?? string.Format(CultureInfo.InvariantCulture, "PID {0}", ProcessId),
    };
}

/// <summary>Pure classification of a matched PID (or lack of one).</summary>
public static class AttributionClassifier
{
    /// <summary>Classifies a matcher result. PID 0 (Idle) and PID 4 (System)
    /// are the kernel, never a user process; a null PID is Unknown when
    /// attribution is running and Unavailable when it cannot run at all.</summary>
    public static AttributionKind Classify(int? processId, bool attributionAvailable) => processId switch
    {
        0 or 4 => AttributionKind.System,
        not null => AttributionKind.Attributed,
        null => attributionAvailable ? AttributionKind.Unknown : AttributionKind.Unavailable,
    };
}

/// <summary>
/// Last-known-owner cache (v2.7.0 Phase 0.4). The live snapshot is replaced
/// wholesale at every poll, so a connection that was present in one poll
/// and gone by the next (closed, or its process exited) lost attribution
/// for any later packets of that flow — retransmits, TIME_WAIT traffic,
/// late UDP replies. This cache remembers every observed row for a bounded
/// TTL and is consulted only when the live snapshot has no match. Entries
/// are keyed by the full row (endpoints + PID), so a different process
/// binding the same endpoint later simply adds its own entry; the live
/// snapshot is always consulted first and wins over the cache.
/// </summary>
public sealed class LastKnownOwnerCache
{
    private readonly object _gate = new();
    private readonly Dictionary<ConnectionRow, DateTimeOffset> _lastSeen = [];
    private readonly TimeSpan _ttl;

    /// <summary>Creates a cache; TTL defaults to 30 s, clamped to 1 s..10 min.</summary>
    public LastKnownOwnerCache(TimeSpan? ttl = null)
    {
        var value = ttl ?? TimeSpan.FromSeconds(30);
        _ttl = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1)
            : value > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : value;
    }

    /// <summary>How long an observed row remains attributable after last sighting.</summary>
    public TimeSpan Ttl => _ttl;

    /// <summary>Rows currently remembered (unexpired as of the last prune).</summary>
    public int Count
    {
        get { lock (_gate) { return _lastSeen.Count; } }
    }

    /// <summary>Records rows from a fresh snapshot, refreshing their TTL.</summary>
    public void Observe(IReadOnlyList<ConnectionRow> rows, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rows);
        lock (_gate)
        {
            foreach (var row in rows) _lastSeen[row] = now;
            PruneLocked(now);
        }
    }

    /// <summary>Matches a packet against the remembered rows (same matcher
    /// as the live snapshot), or null when nothing unexpired matches.</summary>
    public int? Match(DecodedPacket packet, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ConnectionTableSnapshot snapshot;
        lock (_gate)
        {
            PruneLocked(now);
            snapshot = new ConnectionTableSnapshot([.. _lastSeen.Keys]);
        }
        return ProcessAttributionMatcher.Match(packet, snapshot);
    }

    private void PruneLocked(DateTimeOffset now)
    {
        List<ConnectionRow>? expired = null;
        foreach (var (row, seen) in _lastSeen)
        {
            if (now - seen > _ttl) (expired ??= []).Add(row);
        }
        if (expired is null) return;
        foreach (var row in expired) _lastSeen.Remove(row);
    }
}

/// <summary>
/// Polls the Windows TCP/UDP owner-PID tables (iphlpapi) on a timer into an
/// immutable snapshot swapped atomically, and resolves process names with a
/// PID→name cache. On non-Windows hosts it compiles and simply never matches.
/// Attribution is best-effort, but v2.7.0 closes the coverage gaps that made
/// some applications' traffic invisible or mislabelled:
/// <list type="bullet">
/// <item>a <see cref="LastKnownOwnerCache"/> keeps connections attributable
/// for a bounded TTL after they vanish from the live snapshot;</item>
/// <item>cached names are keyed with the process start time and re-validated
/// at every snapshot replacement, so a reused PID does not inherit a dead
/// process's name, while an exited process keeps its last-known name;</item>
/// <item>every packet is classified honestly — Attributed, System (PID 0/4),
/// Unknown or Unavailable — via <see cref="ResolveAttribution"/>, so a packet
/// is never dropped or given a wrong process for lack of attribution.</item>
/// </list>
/// A connection created AND closed entirely between two polls is never
/// observed by any poll and cannot be attributed after the fact; its
/// packets classify as Unknown. The default poll interval is never tightened
/// below 1 s — the cache, not faster polling, covers the gap.
/// </summary>
public sealed class ProcessAttributionService : IDisposable
{
    /// <summary>Display/bucket label for kernel-owned endpoints (PID 0/4).</summary>
    public const string SystemProcessName = "System";

    /// <summary>Display/bucket label when attribution cannot run at all.</summary>
    public const string UnavailableProcessName = "Unavailable";

    private readonly TimeSpan _pollInterval;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<int, DateTimeOffset?> _startTimeProvider;
    private readonly Func<int, string?> _nameResolver;
    private readonly LastKnownOwnerCache _ownerCache;
    // PID → (process start time when resolved, name). The start time is the
    // process identity: a reused PID has a different one (v2.7.0).
    /// <summary>One cached process name (v2.9.0, finding 16): the round
    /// counters let validation expire entries that used to live forever —
    /// a null name cached during a process-exit race (which pinned the
    /// PID to "PID n" until app restart when the PID was reused) and
    /// entries for PIDs that left the connection table long ago.</summary>
    private sealed class NameCacheEntry
    {
        public required DateTimeOffset? StartTime { get; init; }
        public required string? Name { get; init; }
        public int AbsentRounds;
        public int NullRounds;
    }

    private readonly ConcurrentDictionary<int, NameCacheEntry> _nameCache = new();
    private readonly object _timerGate = new();
    private Timer? _timer;
    private ConnectionTableSnapshot _snapshot = ConnectionTableSnapshot.Empty;
    private bool _available;
    private bool _disposed;

    /// <summary>Creates the service with a poll interval (default 2 s, clamped to 250 ms..60 s).
    /// The remaining parameters are test seams: a clock for the owner cache,
    /// and process-identity/name providers (defaults read the real OS process).</summary>
    public ProcessAttributionService(
        TimeSpan? pollInterval = null,
        TimeSpan? ownerCacheTtl = null,
        Func<DateTimeOffset>? clock = null,
        Func<int, DateTimeOffset?>? processStartTimeProvider = null,
        Func<int, string?>? processNameResolver = null)
    {
        var interval = pollInterval ?? TimeSpan.FromSeconds(2);
        _pollInterval = interval < TimeSpan.FromMilliseconds(250)
            ? TimeSpan.FromMilliseconds(250)
            : interval > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : interval;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _startTimeProvider = processStartTimeProvider ?? DefaultProcessStartTime;
        _nameResolver = processNameResolver ?? DefaultProcessName;
        _ownerCache = new LastKnownOwnerCache(ownerCacheTtl);
    }

    /// <summary>The current immutable snapshot (never null).</summary>
    public ConnectionTableSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>True once attribution data exists (polling started on
    /// Windows, or a snapshot was supplied). False means owner tables cannot
    /// be read here at all and packets classify as Unavailable.</summary>
    public bool IsAvailable => Volatile.Read(ref _available);

    /// <summary>The last-known-owner cache consulted after the live snapshot.</summary>
    public LastKnownOwnerCache LastKnownOwners => _ownerCache;

    /// <summary>Starts polling. Idempotent. No-op off Windows (snapshot stays empty).</summary>
    public void Start()
    {
        lock (_timerGate)
        {
            if (_disposed || _timer is not null) return;
            if (!OperatingSystem.IsWindows()) return;
            Refresh();
            Volatile.Write(ref _available, true);
            _timer = new Timer(_ => Refresh(), null, _pollInterval, _pollInterval);
        }
    }

    /// <summary>Stops polling. Idempotent.</summary>
    public void Stop()
    {
        lock (_timerGate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>Tries to attribute a packet to a process (live snapshot,
    /// then the last-known-owner cache). True for Attributed and System.</summary>
    public bool TryGetProcess(DecodedPacket packet, out int pid, out string? processName)
    {
        var result = ResolveAttribution(packet);
        pid = result.ProcessId;
        processName = result.ProcessName;
        return result.Kind is AttributionKind.Attributed or AttributionKind.System;
    }

    /// <summary>Attributes a packet with an honest classification: the live
    /// snapshot first, the last-known-owner cache second, and System /
    /// Unknown / Unavailable when no process can be named.</summary>
    public AttributionResult ResolveAttribution(DecodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var pid = ProcessAttributionMatcher.Match(packet, Snapshot)
            ?? _ownerCache.Match(packet, _clock());
        return AttributionClassifier.Classify(pid, IsAvailable) switch
        {
            AttributionKind.System => new AttributionResult(AttributionKind.System, pid!.Value, SystemProcessName),
            AttributionKind.Attributed => new AttributionResult(AttributionKind.Attributed, pid!.Value, ResolveProcessName(pid.Value)),
            var kind => new AttributionResult(kind, 0, null),
        };
    }

    /// <summary>Replaces the current snapshot (also used by tests / manual refresh).
    /// The replaced rows feed the last-known-owner cache, and cached process
    /// names are re-validated against live process identities.</summary>
    public void SetSnapshot(ConnectionTableSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _snapshot, snapshot);
        Volatile.Write(ref _available, true);
        _ownerCache.Observe(snapshot.Rows, _clock());
        ValidateNameCache(snapshot.Rows);
    }

    private string? ResolveProcessName(int pid)
    {
        if (_nameCache.TryGetValue(pid, out var cached)) return cached.Name;
        var startTime = _startTimeProvider(pid);
        var name = _nameResolver(pid);
        _nameCache[pid] = new NameCacheEntry { StartTime = startTime, Name = name };
        return name;
    }

    /// <summary>
    /// PID-reuse guard, run at every snapshot replacement: for PIDs still
    /// present in the table, a cached name whose recorded process start time
    /// differs from the live process's start time belongs to a dead process
    /// that previously held the PID — drop it so the next lookup resolves
    /// the current owner. When either start time is unobtainable (system
    /// processes, access denied) the entry is left alone — no evidence
    /// of reuse.
    /// v2.9.0 (finding 16) adds the two expiries the guard used to lack:
    /// a cached NULL name (a lookup that raced a process exit) is dropped
    /// after a few rounds so a reused PID gets re-resolved instead of
    /// displaying "PID n" forever, and entries for PIDs absent from the
    /// table are pruned after a long absence so the cache cannot grow
    /// monotonically over a long capture. Short absences are still kept:
    /// they are the last-known names the owner cache attributes to.
    /// </summary>
    private void ValidateNameCache(IReadOnlyList<ConnectionRow> rows)
    {
        if (_nameCache.IsEmpty) return;
        var live = new HashSet<int>();
        foreach (var row in rows) live.Add(row.ProcessId);
        foreach (var (pid, entry) in _nameCache)
        {
            if (!live.Contains(pid))
            {
                if (++entry.AbsentRounds > 30) _nameCache.TryRemove(pid, out _);
                continue;
            }
            entry.AbsentRounds = 0;
            if (entry.Name is null)
            {
                if (++entry.NullRounds > 3) _nameCache.TryRemove(pid, out _);
                continue;
            }
            entry.NullRounds = 0;
            var current = _startTimeProvider(pid);
            if (entry.StartTime is { } cached && current is { } now && now != cached)
            {
                _nameCache.TryRemove(pid, out _);
            }
        }
    }

    private static DateTimeOffset? DefaultProcessStartTime(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime;
        }
        catch (Exception)
        {
            // Process exited, or start time is access-denied (system processes).
            return null;
        }
    }

    private static string? DefaultProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception)
        {
            // Process exited between table poll and lookup, or access denied.
            return null;
        }
    }

    private void Refresh()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var rows = WindowsConnectionTable.ReadAll();
            SetSnapshot(new ConnectionTableSnapshot(rows));
        }
        catch (Exception)
        {
            // Keep the previous snapshot; attribution is best-effort.
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }
}

/// <summary>iphlpapi readers for the Windows owner-PID connection tables.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsConnectionTable
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int ErrorInsufficientBuffer = 122;

    public static IReadOnlyList<ConnectionRow> ReadAll()
    {
        var rows = new List<ConnectionRow>();
        ReadTcp(rows, AfInet);
        ReadTcp(rows, AfInet6);
        ReadUdp(rows, AfInet);
        ReadUdp(rows, AfInet6);
        return rows;
    }

    private static void ReadTcp(List<ConnectionRow> rows, int family)
    {
        var size = 0;
        var rc = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0); // TCP_TABLE_OWNER_PID_ALL = 5
        if (rc != ErrorInsufficientBuffer || size <= 0) return;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            rc = GetExtendedTcpTable(buffer, ref size, false, family, 5, 0);
            if (rc != 0) return;
            var count = Marshal.ReadInt32(buffer);
            var offset = buffer + 4;
            if (family == AfInet)
            {
                const int rowSize = 24;
                for (var i = 0; i < count; i++)
                {
                    var p = offset + i * rowSize;
                    var local = new IPAddress((uint)Marshal.ReadInt32(p + 4));
                    var localPort = DecodePort(Marshal.ReadInt32(p + 8));
                    var remote = new IPAddress((uint)Marshal.ReadInt32(p + 12));
                    var remotePort = DecodePort(Marshal.ReadInt32(p + 16));
                    var pid = Marshal.ReadInt32(p + 20);
                    rows.Add(new ConnectionRow(true, local, localPort, remote, remotePort, pid));
                }
            }
            else
            {
                const int rowSize = 56;
                for (var i = 0; i < count; i++)
                {
                    var p = offset + i * rowSize;
                    var local = ReadIPv6(p);
                    var localPort = DecodePort(Marshal.ReadInt32(p + 20));
                    var remote = ReadIPv6(p + 24);
                    var remotePort = DecodePort(Marshal.ReadInt32(p + 44));
                    var pid = Marshal.ReadInt32(p + 52);
                    rows.Add(new ConnectionRow(true, local, localPort, remote, remotePort, pid));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void ReadUdp(List<ConnectionRow> rows, int family)
    {
        var size = 0;
        var rc = GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, 1, 0); // UDP_TABLE_OWNER_PID = 1
        if (rc != ErrorInsufficientBuffer || size <= 0) return;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            rc = GetExtendedUdpTable(buffer, ref size, false, family, 1, 0);
            if (rc != 0) return;
            var count = Marshal.ReadInt32(buffer);
            var offset = buffer + 4;
            if (family == AfInet)
            {
                const int rowSize = 12;
                for (var i = 0; i < count; i++)
                {
                    var p = offset + i * rowSize;
                    var local = new IPAddress((uint)Marshal.ReadInt32(p));
                    var localPort = DecodePort(Marshal.ReadInt32(p + 4));
                    var pid = Marshal.ReadInt32(p + 8);
                    rows.Add(new ConnectionRow(false, local, localPort, IPAddress.Any, 0, pid));
                }
            }
            else
            {
                const int rowSize = 28;
                for (var i = 0; i < count; i++)
                {
                    var p = offset + i * rowSize;
                    var local = ReadIPv6(p);
                    var localPort = DecodePort(Marshal.ReadInt32(p + 20));
                    var pid = Marshal.ReadInt32(p + 24);
                    rows.Add(new ConnectionRow(false, local, localPort, IPAddress.IPv6Any, 0, pid));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IPAddress ReadIPv6(IntPtr p)
    {
        var bytes = new byte[16];
        Marshal.Copy(p, bytes, 0, 16);
        return new IPAddress(bytes);
    }

    // Table ports are stored in network byte order in the low 16 bits.
    private static int DecodePort(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int ipVersion, int tableClass, int reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetExtendedUdpTable(IntPtr table, ref int size, bool order, int ipVersion, int tableClass, int reserved);
}
