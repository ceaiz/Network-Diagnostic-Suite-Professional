using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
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
                if (row.LocalPort != localPort || !row.LocalAddress.Equals(localIp)) continue;
                if (row.RemotePort == remotePort && row.RemoteAddress.Equals(remoteIp))
                {
                    return row.ProcessId; // exact 4-tuple wins immediately
                }
                localOnlyTcp ??= row.ProcessId;
            }
            else if (udpMatch is null && row.LocalPort == localPort && row.LocalAddress.Equals(localIp))
            {
                udpMatch = row.ProcessId;
            }
        }

        // UDP-ish protocols prefer the UDP table; everything else prefers TCP local-only.
        var isUdpProtocol = packet.Protocol is TrafficProtocol.Udp or TrafficProtocol.Quic;
        if (isUdpProtocol) return udpMatch ?? localOnlyTcp;
        return localOnlyTcp ?? udpMatch;
    }
}

/// <summary>
/// Polls the Windows TCP/UDP owner-PID tables (iphlpapi) on a timer into an
/// immutable snapshot swapped atomically, and resolves process names with a
/// PID→name cache. On non-Windows hosts it compiles and simply never matches.
/// Attribution is best-effort: short-lived connections may be missed between
/// polls, and exited processes resolve to a null name.
/// </summary>
public sealed class ProcessAttributionService : IDisposable
{
    private readonly TimeSpan _pollInterval;
    private readonly ConcurrentDictionary<int, string?> _nameCache = new();
    private readonly object _timerGate = new();
    private Timer? _timer;
    private ConnectionTableSnapshot _snapshot = ConnectionTableSnapshot.Empty;
    private bool _disposed;

    /// <summary>Creates the service with a poll interval (default 2 s, clamped to 250 ms..60 s).</summary>
    public ProcessAttributionService(TimeSpan? pollInterval = null)
    {
        var interval = pollInterval ?? TimeSpan.FromSeconds(2);
        _pollInterval = interval < TimeSpan.FromMilliseconds(250)
            ? TimeSpan.FromMilliseconds(250)
            : interval > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : interval;
    }

    /// <summary>The current immutable snapshot (never null).</summary>
    public ConnectionTableSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>Starts polling. Idempotent. No-op off Windows (snapshot stays empty).</summary>
    public void Start()
    {
        lock (_timerGate)
        {
            if (_disposed || _timer is not null) return;
            if (!OperatingSystem.IsWindows()) return;
            Refresh();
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

    /// <summary>Tries to attribute a packet to a process.</summary>
    public bool TryGetProcess(DecodedPacket packet, out int pid, out string? processName)
    {
        pid = 0;
        processName = null;
        var matched = ProcessAttributionMatcher.Match(packet, Snapshot);
        if (matched is null) return false;
        pid = matched.Value;
        processName = ResolveProcessName(pid);
        return true;
    }

    /// <summary>Replaces the current snapshot (also used by tests / manual refresh).</summary>
    public void SetSnapshot(ConnectionTableSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _snapshot, snapshot);
    }

    private string? ResolveProcessName(int pid)
    {
        if (_nameCache.TryGetValue(pid, out var cached)) return cached;
        string? name;
        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
        }
        catch (Exception)
        {
            // Process exited between table poll and lookup, or access denied.
            name = null;
        }
        _nameCache[pid] = name;
        return name;
    }

    private void Refresh()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var rows = WindowsConnectionTable.ReadAll();
            Volatile.Write(ref _snapshot, new ConnectionTableSnapshot(rows));
            // Drop cached names for PIDs no longer present so a reused PID
            // is not permanently labelled with a dead process's name.
            if (_nameCache.Count > 256)
            {
                var live = new HashSet<int>();
                foreach (var row in rows) live.Add(row.ProcessId);
                foreach (var key in _nameCache.Keys)
                {
                    if (!live.Contains(key)) _nameCache.TryRemove(key, out _);
                }
            }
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
