using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>One device found by a LAN discovery scan (v2.0.0).</summary>
/// <param name="Ip">IPv4 address of the device, dotted-quad.</param>
/// <param name="Mac">MAC address in "AA:BB:CC:DD:EE:FF" form, or null when the ARP table had no entry.</param>
/// <param name="Vendor">Vendor resolved from the MAC OUI, or null when unknown / no MAC.</param>
/// <param name="Hostname">Reverse-DNS host name, or null when resolution failed or timed out.</param>
/// <param name="FirstSeenUtc">When this device was first seen (preserved from the baseline when known).</param>
/// <param name="LastSeenUtc">When this device was most recently seen.</param>
public sealed record DiscoveredDevice(
    string Ip,
    string? Mac,
    string? Vendor,
    string? Hostname,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc);

/// <summary>A parsed CIDR block: its network address and prefix length.</summary>
/// <param name="NetworkAddress">The network (first) address of the block.</param>
/// <param name="PrefixLength">Prefix length, 0–32.</param>
public sealed record ParsedCidr(IPAddress NetworkAddress, int PrefixLength)
{
    /// <summary>The canonical "network/prefix" text form.</summary>
    public string Cidr => $"{NetworkAddress}/{PrefixLength}";

    /// <summary>The broadcast (last) address of the block.</summary>
    public IPAddress BroadcastAddress
    {
        get
        {
            var network = IpToUint(NetworkAddress);
            var mask = PrefixLength == 0 ? 0u : 0xFFFFFFFFu << (32 - PrefixLength);
            return UintToIp(network | ~mask);
        }
    }

    internal static uint IpToUint(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        return (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]);
    }

    internal static IPAddress UintToIp(uint value) =>
        IPAddress.Parse($"{value >> 24 & 0xFF}.{value >> 16 & 0xFF}.{value >> 8 & 0xFF}.{value & 0xFF}");
}

/// <summary>
/// LAN discovery (v2.0.0): ping-sweeps the primary local subnet (or the CIDR
/// override from <see cref="DiscoverySettings"/>), enriches responding hosts
/// with MAC / vendor / host name from the ARP table, the offline OUI table and
/// reverse DNS, and diffs the result against a known-device baseline so the
/// caller can alert on new devices. All parsing / range math is in pure static
/// helpers so it is fully unit-testable without touching a real network.
/// This class also carries the pre-2.0 <see cref="ILanDiscoveryService"/>
/// implementation (<see cref="DiscoverAsync(int, int, CancellationToken)"/>,
/// returning <see cref="LanHost"/> rows capped at a /24), which previously
/// lived in TraceAndProbeServices.cs and was moved here, unchanged in
/// behaviour, when the v2.0 service took over this file.
/// </summary>
public sealed class LanDiscoveryService : ILanDiscoveryService
{
    /// <summary>Largest scan range allowed: a /22 (1024 addresses, 1022 usable hosts).</summary>
    public const int MaxPrefixLengthFloor = 22;

    /// <summary>Maximum number of usable hosts returned by <see cref="EnumerateHosts(string)"/>.</summary>
    public const int MaxHosts = 1022;

    private const int MaxParallelism = 32;

    private readonly DeviceBaseline? _baseline;
    private readonly INetworkInventoryService? _inventory;
    private readonly DnsService? _dnsService;
    private readonly PingService _ping = new();

    /// <summary>Creates a discovery service with no baseline (every scan reports fresh first-seen times).</summary>
    public LanDiscoveryService()
    {
    }

    /// <summary>
    /// Legacy constructor used by the DI registration and the diagnostic
    /// orchestrator: inventory + optional DNS service for
    /// <see cref="DiscoverAsync(int, int, CancellationToken)"/>.
    /// </summary>
    public LanDiscoveryService(INetworkInventoryService inventory, DnsService? dns = null)
        : this(inventory, dns, null)
    {
    }

    /// <summary>Full constructor: legacy inventory/DNS dependencies plus a v2.0 baseline.</summary>
    public LanDiscoveryService(INetworkInventoryService inventory, DnsService? dns, DeviceBaseline? baseline)
    {
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _dnsService = dns;
        _baseline = baseline;
    }

    /// <summary>Creates a discovery service that preserves first-seen times from <paramref name="baseline"/>.</summary>
    public LanDiscoveryService(DeviceBaseline? baseline)
    {
        _baseline = baseline;
    }

    /// <summary>Creates a discovery service whose baseline lives at <paramref name="baselineFilePath"/>.</summary>
    public LanDiscoveryService(string? baselineFilePath)
    {
        _baseline = string.IsNullOrWhiteSpace(baselineFilePath) ? null : new DeviceBaseline(baselineFilePath);
    }

    /// <summary>The baseline used to preserve first-seen times, or null when none was supplied.</summary>
    public DeviceBaseline? Baseline => _baseline;

    // ---- Legacy ILanDiscoveryService implementation (pre-2.0, /24-capped) ----

    /// <summary>
    /// Pre-2.0 LAN sweep returning <see cref="LanHost"/> rows: scans the
    /// primary adapter's subnet capped at a /24, by design, to remain inside
    /// authorized local scope. Kept for the diagnostic orchestrator, the
    /// topology view and existing call sites; new code should use
    /// <see cref="ScanAsync(DiscoverySettings, CancellationToken)"/>.
    /// </summary>
    public async Task<IReadOnlyList<LanHost>> DiscoverAsync(int timeoutMs, int concurrency, CancellationToken ct = default)
    {
        timeoutMs = Math.Clamp(timeoutMs, 100, 3000);
        concurrency = Math.Clamp(concurrency, 1, 128);
        INetworkInventoryService inventory = _inventory ?? new NetworkInventoryService();
        var snapshot = inventory.CollectLocal(includeWifi: false);
        var active = snapshot.Adapters.Where(a => a.Status == "Up")
            .SelectMany(a => a.IPv4.Select(ip => (Adapter: a, Ip: ip)))
            .FirstOrDefault(x => IPAddress.TryParse(x.Ip, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip));
        if (active == default || !IPAddress.TryParse(active.Ip, out var local)) return [];
        var mask = active.Adapter.Netmasks.Select(IPAddress.Parse).FirstOrDefault(m => m.AddressFamily == AddressFamily.InterNetwork);
        if (mask is null) return [];

        var maskValue = ParsedCidr.IpToUint(mask);
        var localValue = ParsedCidr.IpToUint(local);
        if (maskValue < 0xFFFFFF00u)
        {
            // Only /24 or smaller subnets are scanned, by design, to remain inside authorized local scope.
            maskValue = 0xFFFFFF00u;
        }
        var network = localValue & maskValue;
        var broadcast = network | ~maskValue;
        var hostCount = (int)Math.Min(254u, broadcast > network + 1 ? broadcast - network - 1 : 0u);
        var candidates = Enumerable.Range(1, hostCount).Select(i => ParsedCidr.UintToIp(network + (uint)i)).Where(ip => !ip.Equals(local)).ToArray();

        var neighbors = inventory.CollectLocal(includeWifi: false).Neighbors
            .GroupBy(n => n.Address, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().MacAddress, StringComparer.OrdinalIgnoreCase);
        var found = new System.Collections.Concurrent.ConcurrentBag<LanHost>();
        using var gate = new SemaphoreSlim(concurrency);
        var tasks = candidates.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var result = await _ping.PingAsync(ip.ToString(), 1, timeoutMs, 10, ct);
                var packet = result.Packets.Count > 0 ? result.Packets[0] : null;
                if (packet?.Success == true)
                {
                    neighbors.TryGetValue(ip.ToString(), out var mac);
                    var hostname = _dnsService is not null
                        ? await _dnsService.ReverseLookupAsync(ip, ct)
                        : await ResolveHostnameAsync(ip.ToString(), timeoutMs, ct);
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
        return [.. found.OrderBy(h => ParsedCidr.IpToUint(IPAddress.Parse(h.Address)))];
    }

    // ---- CIDR helpers (pure) ----

    /// <summary>
    /// Parses a CIDR string such as "192.168.1.0/24". Host bits in the address
    /// are masked off, so "192.168.1.37/24" yields the 192.168.1.0/24 block.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not a valid IPv4 CIDR block.</exception>
    public static ParsedCidr ParseCidr(string cidr)
    {
        if (TryParseCidr(cidr, out var parsed, out var error) && parsed is not null)
            return parsed;
        throw new ArgumentException(error, nameof(cidr));
    }

    /// <summary>Non-throwing form of <see cref="ParseCidr"/>.</summary>
    public static bool TryParseCidr(string? cidr, out ParsedCidr? parsed, out string error)
    {
        parsed = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(cidr))
        {
            error = "Enter a CIDR block in the form 192.168.1.0/24.";
            return false;
        }

        var parts = cidr.Trim().Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            error = "Use the form address/prefix, e.g. 192.168.1.0/24.";
            return false;
        }

        if (!IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            error = $"'{parts[0]}' is not a valid IPv4 address.";
            return false;
        }

        if (!int.TryParse(parts[1], out var prefix) || prefix is < 0 or > 32)
        {
            error = "Prefix length must be between 0 and 32.";
            return false;
        }

        var mask = prefix == 0 ? 0u : 0xFFFFFFFFu << (32 - prefix);
        var network = ParsedCidr.IpToUint(ip) & mask;
        parsed = new ParsedCidr(ParsedCidr.UintToIp(network), prefix);
        return true;
    }

    /// <summary>
    /// Enumerates the usable host addresses of a CIDR block, skipping the
    /// network and broadcast addresses. Ranges larger than a /22 are capped
    /// at the first <see cref="MaxHosts"/> (1022) hosts so a stray /8 or /16
    /// override can never turn a scan into millions of probes. A /31 yields
    /// both addresses and a /32 yields its single address (point-to-point /
    /// host-route semantics, matching <see cref="Core.Utils.SubnetCalculator"/>).
    /// </summary>
    public static IReadOnlyList<IPAddress> EnumerateHosts(string cidr) =>
        EnumerateHosts(ParseCidr(cidr));

    /// <summary>Enumerates the usable host addresses of a parsed CIDR block; see <see cref="EnumerateHosts(string)"/>.</summary>
    public static IReadOnlyList<IPAddress> EnumerateHosts(ParsedCidr cidr)
    {
        ArgumentNullException.ThrowIfNull(cidr);
        var network = ParsedCidr.IpToUint(cidr.NetworkAddress);
        var total = cidr.PrefixLength >= 32 ? 1L : 1L << (32 - cidr.PrefixLength);

        long firstOffset, count;
        if (cidr.PrefixLength >= 31)
        {
            firstOffset = 0;
            count = total;
        }
        else
        {
            firstOffset = 1;
            count = total - 2;
        }

        if (count > MaxHosts)
            count = MaxHosts;

        var hosts = new List<IPAddress>((int)count);
        for (long i = 0; i < count; i++)
            hosts.Add(ParsedCidr.UintToIp(network + (uint)(firstOffset + i)));
        return hosts;
    }

    /// <summary>Enumerates the usable host addresses of the block <paramref name="network"/>/<paramref name="prefixLength"/>.</summary>
    public static IReadOnlyList<IPAddress> EnumerateHosts(IPAddress network, int prefixLength) =>
        EnumerateHosts(new ParsedCidr(
            ParsedCidr.UintToIp(ParsedCidr.IpToUint(network) & (prefixLength == 0 ? 0u : 0xFFFFFFFFu << (32 - prefixLength))),
            prefixLength));

    /// <summary>True when <paramref name="address"/> lies inside the CIDR block (network and broadcast included).</summary>
    public static bool SubnetContains(string cidr, string address) =>
        IPAddress.TryParse(address, out var ip) && SubnetContains(cidr, ip);

    /// <summary>True when <paramref name="address"/> lies inside the CIDR block (network and broadcast included).</summary>
    public static bool SubnetContains(string cidr, IPAddress address) =>
        SubnetContains(ParseCidr(cidr), address);

    /// <summary>True when <paramref name="address"/> lies inside the parsed CIDR block.</summary>
    public static bool SubnetContains(ParsedCidr cidr, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(cidr);
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var mask = cidr.PrefixLength == 0 ? 0u : 0xFFFFFFFFu << (32 - cidr.PrefixLength);
        return (ParsedCidr.IpToUint(address) & mask) == ParsedCidr.IpToUint(cidr.NetworkAddress);
    }

    /// <summary>True when <paramref name="address"/> lies inside <paramref name="network"/>/<paramref name="prefixLength"/>.</summary>
    public static bool SubnetContains(IPAddress network, int prefixLength, IPAddress address) =>
        SubnetContains(new ParsedCidr(network, prefixLength), address);

    // ---- ARP table parsing (pure) ----

    private static readonly Regex ArpLine = new(
        @"\b(?<ip>\d{1,3}(?:\.\d{1,3}){3})\b\s+(?<mac>[0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})\b",
        RegexOptions.Compiled);

    /// <summary>
    /// Parses Windows <c>arp -a</c> output into an IP → MAC map. MACs are
    /// normalized to uppercase colon form ("AA:BB:CC:DD:EE:FF"). Interface
    /// header lines, column headers, incomplete entries and the all-ones
    /// broadcast / multicast pseudo-entries are skipped; when an IP appears
    /// more than once the first entry wins. The same parser also accepts
    /// colon-separated MACs, so Linux <c>ip neigh</c>-style lines parse too.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseArpTable(string? output)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output))
            return map;

        foreach (var line in output.Split('\n'))
        {
            var match = ArpLine.Match(line);
            if (!match.Success)
                continue;
            var ip = match.Groups["ip"].Value;
            if (!IPAddress.TryParse(ip, out var parsedIp) || parsedIp.AddressFamily != AddressFamily.InterNetwork)
                continue;
            var mac = MacVendorService.Normalize(match.Groups["mac"].Value);
            if (mac is null)
                continue;
            // Skip broadcast / multicast pseudo-entries that arp -a lists as static.
            if (mac is "FF:FF:FF:FF:FF:FF" || mac.StartsWith("01:00:5E", StringComparison.OrdinalIgnoreCase))
                continue;
            map.TryAdd(ip, mac);
        }
        return map;
    }

    // ---- Scan range resolution ----

    /// <summary>
    /// Resolves the CIDR to scan: <see cref="DiscoverySettings.SubnetOverride"/>
    /// when set, otherwise the primary local IPv4 subnet derived from the
    /// local address and subnet mask reported by <see cref="NetworkInventoryService"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The override is set but is not a valid CIDR block.</exception>
    /// <exception cref="InvalidOperationException">No override is set and no usable local subnet was found.</exception>
    public static string ResolveScanCidr(DiscoverySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!string.IsNullOrWhiteSpace(settings.SubnetOverride))
            return ParseCidr(settings.SubnetOverride).Cidr;
        return GetLocalSubnetCidr()
            ?? throw new InvalidOperationException(
                "Could not determine the primary local IPv4 subnet. Set a subnet override in the discovery settings.");
    }

    /// <summary>Convenience overload taking the whole <see cref="AppSettings"/>.</summary>
    public static string ResolveScanCidr(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ResolveScanCidr(settings.Discovery ?? new DiscoverySettings());
    }

    /// <summary>
    /// Determines the primary local IPv4 subnet as a CIDR string, reusing
    /// <see cref="NetworkInventoryService"/> (its gateway / address / mask
    /// inventory), preferring an up adapter that has a gateway. Returns null
    /// when no adapter carries both an IPv4 address and a subnet mask.
    /// </summary>
    public static string? GetLocalSubnetCidr()
    {
        try
        {
            var inventory = new NetworkInventoryService().CollectLocal(includeWifi: false);
            var candidates = inventory.Adapters
                .Where(a => a.Status == "Up")
                .SelectMany(a => a.IPv4.Zip(a.Netmasks, (ip, mask) => (Adapter: a, Ip: ip, Mask: mask)))
                .ToList();
            if (candidates.Count == 0)
                return null;
            // Prefer an adapter that owns the default gateway, then any up adapter.
            var chosen = candidates.FirstOrDefault(c => inventory.DefaultGateway is not null && c.Adapter.Gateways.Contains(inventory.DefaultGateway));
            if (chosen.Ip is null)
                chosen = candidates[0];
            if (!IPAddress.TryParse(chosen.Ip, out var ip))
                return null;
            if (!IPAddress.TryParse(chosen.Mask, out var maskIp))
                return null;

            var mask = ParsedCidr.IpToUint(maskIp);
            var prefix = System.Numerics.BitOperations.PopCount(mask);
            var network = ParsedCidr.IpToUint(ip) & mask;
            return $"{ParsedCidr.UintToIp(network)}/{prefix}";
        }
        catch (Exception ex) when (ex is NetworkInformationException or SocketException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---- Scanning ----

    /// <summary>
    /// Ping-sweeps the resolved scan range with bounded parallelism, then
    /// enriches each responding host with its ARP MAC, OUI vendor and reverse
    /// DNS host name. Host-name failures yield a null host name rather than
    /// failing the scan. Results are ordered by IP address.
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredDevice>> ScanAsync(DiscoverySettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var cidr = ResolveScanCidr(settings);
        var timeoutMs = Math.Clamp(settings.ScanTimeoutMs, 50, 5000);
        var hosts = EnumerateHosts(cidr);
        var now = DateTimeOffset.UtcNow;

        var ping = new PingService();
        var responding = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var gate = new SemaphoreSlim(MaxParallelism);
        var probes = hosts.Select(async host =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var ipText = host.ToString();
                if (await ping.IsReachableAsync(ipText, timeoutMs, ct).ConfigureAwait(false))
                    responding.Add(ipText);
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(probes).ConfigureAwait(false);

        var arp = ReadArpTable();
        var known = _baseline?.Devices ?? [];

        var devices = new List<DiscoveredDevice>();
        foreach (var ipText in responding)
        {
            ct.ThrowIfCancellationRequested();
            arp.TryGetValue(ipText, out var mac);
            var vendor = mac is null ? null : OuiVendorLookup.Lookup(mac) ?? MacVendorService.Lookup(mac).Vendor;
            var hostname = await ResolveHostnameAsync(ipText, timeoutMs, ct).ConfigureAwait(false);
            var prior = known.FirstOrDefault(d =>
                (mac is not null && d.Mac is not null && string.Equals(d.Mac, mac, StringComparison.OrdinalIgnoreCase))
                || string.Equals(d.Ip, ipText, StringComparison.OrdinalIgnoreCase));
            devices.Add(new DiscoveredDevice(
                ipText, mac, vendor, hostname,
                prior?.FirstSeenUtc ?? now, now));
        }

        return [.. devices.OrderBy(d => ParsedCidr.IpToUint(IPAddress.Parse(d.Ip)))];
    }

    /// <summary>Convenience overload taking the whole <see cref="AppSettings"/>.</summary>
    public Task<IReadOnlyList<DiscoveredDevice>> ScanAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ScanAsync(settings.Discovery ?? new DiscoverySettings(), ct);
    }

    /// <summary>Scans with default discovery settings (primary local subnet, default timeout).</summary>
    public Task<IReadOnlyList<DiscoveredDevice>> ScanAsync(CancellationToken ct = default) =>
        ScanAsync(new DiscoverySettings(), ct);

    /// <summary>Reads and parses the OS ARP table; an unreadable table yields an empty map.</summary>
    public static IReadOnlyDictionary<string, string> ReadArpTable()
    {
        var result = OperatingSystem.IsWindows()
            ? CommandLineRunner.Run("arp.exe", "-a", 5000)
            : CommandLineRunner.Run("ip", "neigh", 5000);
        return result.HasOutput ? ParseArpTable(result.Output) : new Dictionary<string, string>();
    }

    private static async Task<string?> ResolveHostnameAsync(string ip, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs * 4, 500, 5000));
            var entry = await Dns.GetHostEntryAsync(ip, ct).WaitAsync(timeout, ct).ConfigureAwait(false);
            var name = entry.HostName?.Trim();
            return string.IsNullOrWhiteSpace(name) || string.Equals(name, ip, StringComparison.OrdinalIgnoreCase)
                ? null
                : name;
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException
            or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// The known-device baseline for LAN discovery (v2.0.0): a JSON file holding
/// the devices from the last accepted scan. <see cref="Diff"/> is pure and
/// compares a baseline against a fresh scan; alerting on new devices is the
/// caller's job (<see cref="DiscoverySettings.AlertOnNewDevice"/>).
/// Devices are matched by MAC when either side carries one, falling back to
/// IP, so a DHCP address change alone does not re-flag a known device.
/// </summary>
public sealed class DeviceBaseline
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _sync = new();
    private List<DiscoveredDevice> _devices = [];

    /// <summary>Creates a baseline persisted at <paramref name="filePath"/> and loads it when the file exists.</summary>
    public DeviceBaseline(string filePath)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("A baseline file path is required.", nameof(filePath))
            : filePath;
        Load();
    }

    /// <summary>Creates an in-memory baseline with no backing file (for tests / pure diffing).</summary>
    public DeviceBaseline()
    {
        FilePath = string.Empty;
    }

    /// <summary>Path of the JSON baseline file, or empty for an in-memory baseline.</summary>
    public string FilePath { get; }

    /// <summary>The devices currently in the baseline, ordered by IP address.</summary>
    public IReadOnlyList<DiscoveredDevice> Devices
    {
        get { lock (_sync) return [.. _devices]; }
    }

    /// <summary>
    /// (Re)loads the baseline from its JSON file. A missing or corrupt file
    /// yields an empty baseline rather than throwing.
    /// </summary>
    public IReadOnlyList<DiscoveredDevice> Load()
    {
        lock (_sync)
        {
            _devices = LoadFromFile(FilePath);
            return [.. _devices];
        }
    }

    /// <summary>Replaces the baseline with <paramref name="devices"/> and persists it to the JSON file (when one is configured).</summary>
    public void Save(IEnumerable<DiscoveredDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        lock (_sync)
        {
            _devices = [.. devices];
            SaveToFile(FilePath, _devices);
        }
    }

    /// <summary>Adds/refreshes <paramref name="devices"/> in the baseline, preserving first-seen times, and persists it.</summary>
    public void Update(IEnumerable<DiscoveredDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        lock (_sync)
        {
            var merged = new List<DiscoveredDevice>(_devices);
            foreach (var device in devices)
            {
                var index = merged.FindIndex(d => SameDevice(d, device));
                if (index >= 0)
                    merged[index] = device with { FirstSeenUtc = merged[index].FirstSeenUtc };
                else
                    merged.Add(device);
            }
            _devices = merged;
            SaveToFile(FilePath, _devices);
        }
    }

    /// <summary>Diffs this baseline against a fresh scan; see <see cref="Diff(IEnumerable{DiscoveredDevice}, IEnumerable{DiscoveredDevice})"/>.</summary>
    public (IReadOnlyList<DiscoveredDevice> NewDevices, IReadOnlyList<DiscoveredDevice> MissingDevices) Diff(
        IEnumerable<DiscoveredDevice> current)
    {
        lock (_sync)
            return Diff(_devices, current);
    }

    /// <summary>
    /// Pure diff: devices in <paramref name="current"/> with no match in
    /// <paramref name="baseline"/> are new; devices in <paramref name="baseline"/>
    /// with no match in <paramref name="current"/> are missing. Matching is by
    /// MAC when either side carries one, falling back to IP.
    /// </summary>
    public static (IReadOnlyList<DiscoveredDevice> NewDevices, IReadOnlyList<DiscoveredDevice> MissingDevices) Diff(
        IEnumerable<DiscoveredDevice> baseline, IEnumerable<DiscoveredDevice> current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        var baselineList = baseline.ToList();
        var currentList = current.ToList();
        var newDevices = currentList.Where(c => !baselineList.Any(b => SameDevice(b, c))).ToList();
        var missingDevices = baselineList.Where(b => !currentList.Any(c => SameDevice(b, c))).ToList();
        return (newDevices, missingDevices);
    }

    internal static bool SameDevice(DiscoveredDevice a, DiscoveredDevice b)
    {
        if (!string.IsNullOrWhiteSpace(a.Mac) && !string.IsNullOrWhiteSpace(b.Mac))
            return string.Equals(NormalizeMac(a.Mac), NormalizeMac(b.Mac), StringComparison.OrdinalIgnoreCase);
        return string.Equals(a.Ip, b.Ip, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeMac(string? mac) =>
        (mac ?? string.Empty).Replace("-", ":").Replace(".", ":").Trim().ToUpperInvariant();

    private static List<DiscoveredDevice> LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return [];
        try
        {
            if (!File.Exists(path))
                return [];
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<DiscoveredDevice>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }
    }

    private static void SaveToFile(string path, IReadOnlyList<DiscoveredDevice> devices)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(devices, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }
}
