using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

public sealed class NetworkInventoryService : INetworkInventoryService, IDisposable
{
    private readonly HttpClient _publicIpClient = new() { Timeout = TimeSpan.FromSeconds(4) };

    // v2.4.0 (Phase 0, CA1001): the service owns its HttpClient. It is a DI
    // singleton, so the container disposes it at host shutdown.
    public void Dispose() => _publicIpClient.Dispose();

    public NetworkInventory CollectLocal(bool includeWifi) => Collect(includeWifi);

    public async Task<NetworkInventory> CollectAsync(bool includeWifi, bool resolvePublicIp, CancellationToken ct = default)
    {
        // v2.9.0 (Part C, finding 5): Collect() is fully synchronous and
        // spawns route.exe / arp.exe / netsh.exe with multi-second
        // WaitForExit timeouts (~14 s worst case). It used to run inline
        // here, i.e. on the CALLER's thread — the WPF dispatcher for the
        // Dashboard refresh — freezing the UI for the whole prefix.
        var inventory = await Task.Run(() => Collect(includeWifi), ct).ConfigureAwait(false);
        if (!resolvePublicIp) return inventory;
        var (ip, error) = await GetPublicIpAsync(ct);
        bool? ipv4 = null, ipv6 = null;
        var ping = new PingService();
        ipv4 = await ping.IsReachableAsync("1.1.1.1", 1500, ct);
        ipv6 = await ping.IsReachableAsync("2606:4700:4700::1111", 1500, ct);
        return inventory with { PublicIp = ip, PublicIpError = error, IPv4Internet = ipv4, IPv6Internet = ipv6 };
    }

    private static NetworkInventory Collect(bool includeWifi)
    {
        var adapters = new List<AdapterInfoModel>();
        foreach (var nic in SafeGetInterfaces())
        {
            try
            {
                var properties = nic.GetIPProperties();
                var ipv4 = properties.UnicastAddresses.Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(x => x.Address.ToString()).ToList();
                var ipv6 = properties.UnicastAddresses.Where(x => x.Address.AddressFamily == AddressFamily.InterNetworkV6 && !x.Address.IsIPv6LinkLocal)
                    .Select(x => x.Address.ToString()).ToList();
                var masks = properties.UnicastAddresses
                    .Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork && x.IPv4Mask is not null)
                    .Select(x => x.IPv4Mask!.ToString()).ToList();
                var gateways = properties.GatewayAddresses.Select(x => x.Address.ToString())
                    .Where(g => g != "0.0.0.0" && g != "::").ToList();
                var dns = properties.DnsAddresses.Select(x => x.ToString()).ToList();
                var type = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.FastEthernetFx
                        or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.GigabitEthernet => "Ethernet",
                    NetworkInterfaceType.Loopback => "Loopback",
                    NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel => "VPN/Tunnel",
                    _ when nic.Description.Contains("virtual", StringComparison.OrdinalIgnoreCase)
                        || nic.Name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) => "Virtual",
                    _ => nic.NetworkInterfaceType.ToString()
                };
                var stats = nic.GetIPStatistics();
                var mac = nic.GetPhysicalAddress().ToString();
                adapters.Add(new AdapterInfoModel(
                    nic.Name, nic.Description, type, nic.OperationalStatus.ToString(),
                    mac.Length > 0 ? string.Join(':', Enumerable.Range(0, mac.Length / 2).Select(i => mac.Substring(i * 2, 2))) : null,
                    ipv4, ipv6, gateways, dns, masks, stats.BytesReceived, stats.BytesSent,
                    properties.GetIPv4Properties()?.Mtu));
            }
            catch (NetworkInformationException)
            {
                // An adapter may disappear mid-enumeration; skip it rather than fail the whole inventory.
            }
        }

        var routes = ParseRoutes();
        var neighbors = ParseNeighbors();
        var wifi = includeWifi ? GetWiFiInfo() : null;
        var gateway = FindDefaultGateway(adapters, routes);
        return new NetworkInventory(adapters, routes, neighbors, wifi, gateway, null, null, null, null, DateTimeOffset.UtcNow);
    }

    public string? GetDefaultGateway()
    {
        var adapters = new List<AdapterInfoModel>();
        foreach (var nic in SafeGetInterfaces())
        {
            try
            {
                var properties = nic.GetIPProperties();
                var ipv4 = properties.UnicastAddresses.Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(x => x.Address.ToString()).ToList();
                var gateways = properties.GatewayAddresses.Select(x => x.Address.ToString())
                    .Where(g => g != "0.0.0.0" && g != "::").ToList();
                adapters.Add(new AdapterInfoModel(nic.Name, nic.Description, "Ethernet", nic.OperationalStatus.ToString(),
                    null, ipv4, [], gateways, [], [], null, null, null));
            }
            catch (NetworkInformationException) { }
        }
        return FindDefaultGateway(adapters, ParseRoutes());
    }

    private static string? FindDefaultGateway(IReadOnlyList<AdapterInfoModel> adapters, IReadOnlyList<RouteModel> routes)
    {
        var viaRoute = routes.Where(r => r.Destination == "0.0.0.0" && IPAddress.TryParse(r.Gateway, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            .OrderBy(r => r.Metric ?? int.MaxValue).FirstOrDefault();
        if (viaRoute is not null) return viaRoute.Gateway;
        return adapters.Where(a => a.Status == "Up").SelectMany(a => a.Gateways)
            .FirstOrDefault(g => IPAddress.TryParse(g, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork);
    }

    private static NetworkInterface[] SafeGetInterfaces()
    {
        try { return NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return []; }
    }

    public async Task<(string? PublicIp, string? Error)> GetPublicIpAsync(CancellationToken ct = default)
    {
        try
        {
            var value = (await _publicIpClient.GetStringAsync("https://api.ipify.org", ct)).Trim();
            return IPAddress.TryParse(value, out _) ? (value, null) : (null, "The IP lookup service returned an invalid address.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (null, ex.Message);
        }
    }

    private static List<RouteModel> ParseRoutes()
    {
        var output = (OperatingSystem.IsWindows() ? CommandLineRunner.Run("route.exe", "print -4", 5000) : CommandLineRunner.Run("ip", "route", 5000)).Output;
        var routes = new List<RouteModel>();
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            var match = Regex.Match(trimmed, @"^(\d{1,3}(?:\.\d{1,3}){3})\s+(\d{1,3}(?:\.\d{1,3}){3})\s+(\d{1,3}(?:\.\d{1,3}){3})\s+(\S+)\s+(\d+)");
            if (match.Success)
                routes.Add(new RouteModel(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value,
                    match.Groups[4].Value, int.TryParse(match.Groups[5].Value, out var metric) ? metric : null));
            else if (!OperatingSystem.IsWindows() && trimmed.StartsWith("default ", StringComparison.Ordinal))
            {
                var gw = Regex.Match(line, @"\bvia\s+(\S+)");
                var dev = Regex.Match(line, @"\bdev\s+(\S+)");
                routes.Add(new RouteModel("0.0.0.0", "0.0.0.0", gw.Success ? gw.Groups[1].Value : "-",
                    dev.Success ? dev.Groups[1].Value : "-", null));
            }
        }
        return routes;
    }

    private static IReadOnlyList<NeighborModel> ParseNeighbors()
    {
        var output = (OperatingSystem.IsWindows() ? CommandLineRunner.Run("arp.exe", "-a", 5000) : CommandLineRunner.Run("ip", "neigh", 5000)).Output;
        var neighbors = new List<NeighborModel>();
        foreach (var line in output.Split('\n'))
        {
            var ip = Regex.Match(line, @"\b(\d{1,3}(?:\.\d{1,3}){3})\b");
            if (!ip.Success) continue;
            var mac = Regex.Match(line, @"\b([0-9a-fA-F]{2}[-:][0-9a-fA-F]{2}[-:][0-9a-fA-F]{2}[-:][0-9a-fA-F]{2}[-:][0-9a-fA-F]{2}[-:][0-9a-fA-F]{2})\b");
            var state = Regex.Match(line, @"\b(dynamic|static|reachable|stale|delay|probe|failed|permanent)\b", RegexOptions.IgnoreCase);
            neighbors.Add(new NeighborModel(ip.Groups[1].Value,
                mac.Success ? mac.Groups[1].Value.Replace('-', ':') : null,
                state.Success ? state.Groups[1].Value : null));
        }
        return [.. neighbors.GroupBy(n => n.Address).Select(g => g.First())];
    }

    public static WiFiInfoModel GetWiFiInfo()
    {
        if (!OperatingSystem.IsWindows())
            return new WiFiInfoModel(null, null, null, null, null, null, "Not Available", null, null);
        var run = CommandLineRunner.Run("netsh.exe", "wlan show interfaces", 4000);
        var output = run.Output;
        if (string.IsNullOrWhiteSpace(output))
            return new WiFiInfoModel(null, null, null, null, null, null,
                run.TimedOut ? "Timed out" : "Not Available", null, null);
        string? Value(string key)
        {
            var match = Regex.Match(output, $@"(?im)^\s*{Regex.Escape(key)}\s*:\s*(.*?)\s*$");
            return match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value) ? match.Groups[1].Value.Trim() : null;
        }
        var channel = Value("Channel");
        var frequency = int.TryParse(channel, out var c) ? ChannelToFrequency(c) : null;
        var rx = Value("Receive rate (Mbps)");
        var tx = Value("Transmit rate (Mbps)");
        var state = Value("State") ?? (output.Contains("There is no wireless interface", StringComparison.OrdinalIgnoreCase) ? "Not Connected" : null);
        return new WiFiInfoModel(Value("SSID"), Value("BSSID"), Value("Signal"), channel, frequency,
            rx is not null && tx is not null ? $"RX {rx} / TX {tx} Mbps" : rx, state ?? "Not Available", Value("Name"), output);
    }

    internal static string ChannelToFrequency(int channel) => channel switch
    {
        >= 1 and <= 14 => channel == 14 ? "2484 MHz" : $"{2407 + channel * 5} MHz",
        >= 32 and <= 177 => $"{5000 + channel * 5} MHz",
        _ => "Not Available"
    };
}
