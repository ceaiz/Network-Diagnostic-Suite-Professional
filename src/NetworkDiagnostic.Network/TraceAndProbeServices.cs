using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

public sealed class TracerouteService : ITracerouteService
{
    private readonly DnsService _dns;
    public TracerouteService(DnsService? dns = null) => _dns = dns ?? new DnsService();

    public async Task<TracerouteResult> TraceAsync(string target, int maxHops, int timeoutMs, CancellationToken ct = default)
    {
        maxHops = Math.Clamp(maxHops, 1, 64);
        timeoutMs = Math.Clamp(timeoutMs, 100, 10000);
        var family = EndpointFamily.IPv4;
        IPAddress address;
        try
        {
            if (IPAddress.TryParse(target, out var literal))
            {
                address = literal;
                family = literal.AddressFamily == AddressFamily.InterNetworkV6 ? EndpointFamily.IPv6 : EndpointFamily.IPv4;
            }
            else
            {
                var addresses = await Dns.GetHostAddressesAsync(target).WaitAsync(TimeSpan.FromSeconds(4), ct);
                address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? addresses.FirstOrDefault()
                    ?? throw new SocketException((int)SocketError.HostNotFound);
                family = address.AddressFamily == AddressFamily.InterNetworkV6 ? EndpointFamily.IPv6 : EndpointFamily.IPv4;
            }
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException)
        {
            var unresolvedHop = new TracerouteHopResult(1, null, null, null, true, "IPv4");
            return new TracerouteResult(target, "IPv4", [unresolvedHop], DateTimeOffset.UtcNow);
        }

        var hops = new List<TracerouteHopResult>();
        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            var hop = await ProbeHopAsync(address, ttl, timeoutMs, ct);
            hops.Add(hop);
            if (!hop.TimedOut && hop.Address is not null && hop.Address.Equals(address.ToString(), StringComparison.OrdinalIgnoreCase)) break;
            if (hop.Address is null && hop.TimedOut && ttl >= 4 && hops.Count(h => h.TimedOut) >= 3 && hops[^1].TimedOut && hops[^2].TimedOut && hops[^3].TimedOut)
            {
                // Three consecutive silent hops after the route started: destination is likely unreachable.
                break;
            }
        }
        return new TracerouteResult(target, family.ToString(), hops, DateTimeOffset.UtcNow);
    }

    private async Task<TracerouteHopResult> ProbeHopAsync(IPAddress address, int ttl, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(address, timeoutMs, new byte[32], new PingOptions(ttl, true))
                .WaitAsync(TimeSpan.FromMilliseconds(timeoutMs + 250), ct);
            var reached = reply.Status == IPStatus.Success;
            var expired = reply.Status == IPStatus.TtlExpired;
            var hopAddress = reply.Address?.ToString();
            string? hostname = reply.Address is null ? null : await _dns.ReverseLookupAsync(reply.Address, ct);
            return new TracerouteHopResult(ttl, hopAddress, hostname,
                reached || expired ? reply.RoundtripTime : null, !(reached || expired), address.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4");
        }
        catch (Exception ex) when (ex is PingException or SocketException or TimeoutException or OperationCanceledException)
        {
            return new TracerouteHopResult(ttl, null, null, null, true, address.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4");
        }
    }
}

public sealed class TcpPortService : ITcpPortService
{
    private static readonly Dictionary<int, string> ServiceNames = new()
    {
        [20] = "FTP-data", [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS",
        [80] = "HTTP", [110] = "POP3", [123] = "NTP", [143] = "IMAP", [443] = "HTTPS", [445] = "SMB",
        [465] = "SMTPS", [587] = "SMTP-submission", [993] = "IMAPS", [995] = "POP3S", [1433] = "SQL-Server",
        [3306] = "MySQL", [3389] = "RDP", [5432] = "PostgreSQL", [5900] = "VNC", [8080] = "HTTP-alt", [8443] = "HTTPS-alt"
    };

    public async Task<PortCheckResult> CheckAsync(string host, int port, int timeoutMs, CancellationToken ct = default)
    {
        var started = DateTimeOffset.UtcNow;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
            return new PortCheckResult(host, port, PortState.Open, ServiceNames.GetValueOrDefault(port, "Unknown"), watch.Elapsed.TotalMilliseconds, null, started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new PortCheckResult(host, port, PortState.Timeout, ServiceNames.GetValueOrDefault(port, "Unknown"), watch.Elapsed.TotalMilliseconds, "Connection timed out.", started);
        }
        catch (TimeoutException)
        {
            return new PortCheckResult(host, port, PortState.Timeout, ServiceNames.GetValueOrDefault(port, "Unknown"), watch.Elapsed.TotalMilliseconds, "Connection timed out.", started);
        }
        catch (SocketException ex)
        {
            var state = ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.HostUnreachable or SocketError.NetworkUnreachable
                ? PortState.Closed : PortState.Unknown;
            return new PortCheckResult(host, port, state, ServiceNames.GetValueOrDefault(port, "Unknown"), watch.Elapsed.TotalMilliseconds, ex.Message, started);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return new PortCheckResult(host, port, PortState.Unknown, ServiceNames.GetValueOrDefault(port, "Unknown"), watch.Elapsed.TotalMilliseconds, ex.Message, started);
        }
    }

    public async Task<IReadOnlyList<PortCheckResult>> ScanAsync(string host, IEnumerable<int>? ports, int timeoutMs, int concurrency, CancellationToken ct = default)
    {
        var targets = (ports ?? [21, 22, 25, 53, 80, 110, 143, 443, 445, 587, 993, 3389, 8080, 8443])
            .Distinct().Where(p => p is >= 1 and <= 65535).ToArray();
        using var gate = new SemaphoreSlim(Math.Clamp(concurrency, 1, 64));
        var tasks = targets.Select(async port =>
        {
            await gate.WaitAsync(ct);
            try { return await CheckAsync(host, port, timeoutMs, ct); }
            finally { gate.Release(); }
        });
        var results = await Task.WhenAll(tasks);
        return [.. results.OrderBy(r => r.Port)];
    }
}

public sealed class LanDiscoveryService : ILanDiscoveryService
{
    private readonly INetworkInventoryService _inventory;
    private readonly DnsService _dns;
    private readonly PingService _ping = new();

    public LanDiscoveryService(INetworkInventoryService inventory, DnsService? dns = null)
    {
        _inventory = inventory;
        _dns = dns ?? new DnsService();
    }

    public async Task<IReadOnlyList<LanHost>> DiscoverAsync(int timeoutMs, int concurrency, CancellationToken ct = default)
    {
        timeoutMs = Math.Clamp(timeoutMs, 100, 3000);
        concurrency = Math.Clamp(concurrency, 1, 128);
        var inventory = _inventory.CollectLocal(includeWifi: false);
        var active = inventory.Adapters.Where(a => a.Status == "Up")
            .SelectMany(a => a.IPv4.Select(ip => (Adapter: a, Ip: ip)))
            .FirstOrDefault(x => IPAddress.TryParse(x.Ip, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip));
        if (active == default || !IPAddress.TryParse(active.Ip, out var local)) return [];
        var mask = active.Adapter.Netmasks.Select(System.Net.IPAddress.Parse).FirstOrDefault(m => m.AddressFamily == AddressFamily.InterNetwork);
        if (mask is null) return [];

        var maskValue = ToUInt(mask);
        var localValue = ToUInt(local);
        if (maskValue < 0xFFFFFF00u)
        {
            // Only /24 or smaller subnets are scanned, by design, to remain inside authorized local scope.
            maskValue = 0xFFFFFF00u;
        }
        var network = localValue & maskValue;
        var broadcast = network | (~maskValue);
        var hostCount = (int)Math.Min(254u, broadcast > network + 1 ? broadcast - network - 1 : 0u);
        var candidates = Enumerable.Range(1, hostCount).Select(i => FromUInt(network + (uint)i)).Where(ip => !ip.Equals(local)).ToArray();

        // ARP snapshot BEFORE the sweep: Windows keeps entries for firewalled devices that
        // never answer ping; reading it first lets us spot them without extra traffic.
        var neighborsBefore = ReadNeighborTable(_inventory);
        var found = new System.Collections.Concurrent.ConcurrentBag<LanHost>();
        using var gate = new SemaphoreSlim(concurrency);
        var tasks = candidates.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var result = await _ping.PingAsync(ip.ToString(), 1, timeoutMs, 10, ct);
                var packet = result.Packets.FirstOrDefault();
                if (packet?.Success != true)
                {
                    // First packet often only completes the ARP exchange on a quiet host;
                    // a retry turns "missing device" into "present device" (accuracy fix).
                    await Task.Delay(40, ct);
                    result = await _ping.PingAsync(ip.ToString(), 1, timeoutMs, 10, ct);
                    packet = result.Packets.FirstOrDefault();
                }
                if (packet?.Success == true)
                {
                    neighborsBefore.TryGetValue(ip.ToString(), out var mac);
                    var hostname = await _dns.ReverseLookupAsync(ip, ct);
                    found.Add(new LanHost(ip.ToString(), hostname, mac, null, true, packet.RoundTripMs));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                // A single unreachable candidate must not stop the authorized local sweep.
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);

        // ARP snapshot AFTER the sweep: responses produced fresh entries, and devices that
        // block ICMP (TVs, IoT, hardened PCs) are now visible so they appear in the graph
        // as unverified nodes instead of being omitted entirely.
        var neighborsAfter = ReadNeighborTable(_inventory);
        foreach (var (address, mac) in neighborsAfter)
        {
            if (!IPAddress.TryParse(address, out var neighborIp)) continue;
            if (neighborIp.Equals(local)) continue;
            if (ToUInt(neighborIp) < network || ToUInt(neighborIp) > broadcast) continue;
            if (found.Any(h => string.Equals(h.Address, address, StringComparison.OrdinalIgnoreCase))) continue;
            found.Add(new LanHost(address, null, mac, null, false, null));
        }

        return [.. found.OrderBy(h => ToUInt(IPAddress.Parse(h.Address)))];
    }

    private static Dictionary<string, string?> ReadNeighborTable(INetworkInventoryService inventory)
    {
        try
        {
            return inventory.CollectLocal(includeWifi: false).Neighbors
                .Where(n => IsRoutableUnicast(n.Address) && n.MacAddress is not null
                    && !n.MacAddress.Replace(":", "").All(c => c == '0' || c == 'f'))
                .GroupBy(n => n.Address, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().MacAddress, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Filters multicast, broadcast and loopback noise that ARP tables contain.</summary>
    public static bool IsRoutableUnicast(string address)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        if ((value >> 24) is 224 or 255 or 0 or 127) return false; // multicast/broadcast/this-network/loopback
        if ((value & 0xFFu) == 0xFFu) return false; // subnet broadcast
        return true;
    }

    private static uint ToUInt(IPAddress ip) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
    private static IPAddress FromUInt(uint value)
    {
        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return new IPAddress(bytes);
    }
}

public sealed class PathMtuService : IPathMtuService
{
    public async Task<PathMtuResultModel> DiscoverAsync(string target, int timeoutMs, CancellationToken ct = default)
    {
        timeoutMs = Math.Clamp(timeoutMs, 100, 10000);
        IPAddress? address;
        try
        {
            if (IPAddress.TryParse(target, out var literal)) address = literal;
            else address = (await Dns.GetHostAddressesAsync(target).WaitAsync(TimeSpan.FromSeconds(4), ct))
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException)
        {
            return new PathMtuResultModel(target, null, 0, false, "Could not resolve the target: " + ex.Message, DateTimeOffset.UtcNow);
        }
        if (address is null || address.AddressFamily != AddressFamily.InterNetwork)
            return new PathMtuResultModel(target, null, 0, false, "Path-MTU discovery supports IPv4 targets only.", DateTimeOffset.UtcNow);

        var lowest = 256;
        var highest = 1472; // 1500 - 28 bytes of IPv4 + ICMP headers.
        var tested = 0;
        if (!await ProbeAsync(address, lowest, timeoutMs, ct, () => tested++))
            return new PathMtuResultModel(target, null, tested, false,
                "Even the 256-byte DF-set probe received no reply; ICMP filtering or unreachability makes the result inconclusive.", DateTimeOffset.UtcNow);
        while (lowest < highest)
        {
            ct.ThrowIfCancellationRequested();
            var middle = lowest + (highest - lowest + 1) / 2;
            if (await ProbeAsync(address, middle, timeoutMs, ct, () => tested++)) lowest = middle;
            else highest = middle - 1;
        }
        var mtu = lowest + 28;
        var detail = lowest == 1472
            ? "The maximum probe (1500-byte IPv4 packet) succeeded; path MTU is at least 1500 bytes."
            : $"Largest successful DF-set payload was {lowest} bytes; estimated IPv4 path MTU is {mtu} bytes. ICMP filtering can affect this estimate.";
        return new PathMtuResultModel(target, mtu, tested, true, detail, DateTimeOffset.UtcNow);
    }

    private static async Task<bool> ProbeAsync(IPAddress address, int payloadSize, int timeoutMs, CancellationToken ct, Action countProbe)
    {
        countProbe();
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(address, timeoutMs, new byte[payloadSize], new PingOptions(64, true))
                .WaitAsync(TimeSpan.FromMilliseconds(timeoutMs + 250), ct);
            return reply.Status == IPStatus.Success;
        }
        catch (Exception ex) when (ex is PingException or TimeoutException or OperationCanceledException or SocketException)
        {
            return false;
        }
    }
}
