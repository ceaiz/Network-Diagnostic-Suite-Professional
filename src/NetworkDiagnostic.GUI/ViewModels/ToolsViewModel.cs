using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.ViewModels;

public enum ToolKind
{
    Ping, Traceroute, DnsLookup, ReverseDns, TcpPortChecker, IpScanner, SubnetCalculator,
    Whois, ArpTable, RouteTable, NetworkInterfaces, PublicIpInfo, MacLookup, HttpHeaders,
    SslCertificate, SpeedTest, WiFiAnalyzer, ContinuousTraceroute,
    WakeOnLan, NtpCheck, NatCheck
}

public sealed record ToolDefinition(ToolKind Kind, string Name, string Glyph, string Description,
    string TargetLabel, string TargetPlaceholder, bool NeedsTarget,
    string DetailLabel, string DetailPlaceholder, bool NeedsDetail, string? DetailDefault = null);

public partial class ToolsViewModel : ObservableObject
{
    private readonly IPingService _ping;
    private readonly ITracerouteService _trace;
    private readonly IDnsService _dns;
    private readonly DnsCache _dnsCache;
    private readonly ITcpPortService _ports;
    private readonly ILanDiscoveryService _lan;
    private readonly IHttpProbeService _http;
    private readonly IBandwidthTestService _bandwidth;
    private readonly NetworkInventoryService _inventory;
    private readonly GeoIpService _geoIp;
    private readonly WhoisService _whois;
    private readonly WiFiSurveyService _wifiSurvey;
    private readonly WakeOnLanService _wakeOnLan;
    private readonly NtpService _ntp;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private CancellationTokenSource? _cancellation;

    public ToolsViewModel(IPingService ping, ITracerouteService trace, IDnsService dns, DnsCache dnsCache,
        ITcpPortService ports, ILanDiscoveryService lan, IHttpProbeService http, IBandwidthTestService bandwidth,
        NetworkInventoryService inventory, GeoIpService geoIp, WhoisService whois,
        WiFiSurveyService wifiSurvey, WakeOnLanService wakeOnLan, NtpService ntp,
        ISettingsService settings, IUiNotifier notifier)
    {
        _ping = ping; _trace = trace; _dns = dns; _dnsCache = dnsCache; _ports = ports; _lan = lan; _http = http;
        _bandwidth = bandwidth; _inventory = inventory; _geoIp = geoIp; _whois = whois;
        _wifiSurvey = wifiSurvey; _wakeOnLan = wakeOnLan; _ntp = ntp;
        _settings = settings; _notifier = notifier;
        Tools =
        [
            new(ToolKind.Ping, "Ping Test", "\uE721", "ICMP echo to a host with per-packet results and statistics.",
                "Host or IP", "1.1.1.1", true, "Packet count (1-20)", "4", true, "4"),
            new(ToolKind.Traceroute, "Traceroute", "\uE9F5", "Shows the hops packets take to the destination (ICMP TTL expiry).",
                "Host or IP", "1.1.1.1", true, "Max hops (1-30)", "20", true, "20"),
            new(ToolKind.ContinuousTraceroute, "MTR (Continuous Traceroute)", "\uE895", "Repeats the trace and accumulates per-hop loss and latency statistics (MTR-style). Cancel stops early; the table prints every 5 cycles and at the end.",
                "Host or IP", "1.1.1.1", true, "Cycles (1-200)", "20", true, "20"),
            new(ToolKind.DnsLookup, "DNS Lookup", "\uE704", "Full DNS wire query: A, AAAA, MX, TXT, NS, CNAME, PTR with any resolver.",
                "Domain name", "cloudflare.com", true, "Record type", "A / AAAA / MX / TXT / NS / CNAME / PTR", true, "A"),
            new(ToolKind.ReverseDns, "Reverse DNS", "\uE8CB", "Resolves an IP address back to its host name (PTR).",
                "IP address", "1.1.1.1", true, "", "", false),
            new(ToolKind.TcpPortChecker, "TCP Port Checker", "\uE8EA", "Tests whether TCP ports are open, closed or filtered.",
                "Host or IP", "1.1.1.1", true, "Ports (list or range)", "443, 80, 8080-8082", true, "443, 80, 8080-8082"),
            new(ToolKind.IpScanner, "IP Scanner", "\uE809", "Ping sweep of the local /24 subnet with MAC and hostname enrichment.",
                "(local subnet)", "", false, "", "", false),
            new(ToolKind.SubnetCalculator, "Subnet Calculator", "\uE965", "Network, broadcast, host range, mask, class and scope for any IPv4 CIDR.",
                "Address/prefix or mask", "192.168.1.10/24", true, "Split prefix (optional)", "e.g. 26 to split into subnets", false),
            new(ToolKind.Whois, "WHOIS Lookup", "\uE8A5", "Domain ownership: registrar, dates and name servers (RFC 3912 over TCP/43).",
                "Domain", "example.com", true, "", "", false),
            new(ToolKind.ArpTable, "ARP Table", "\uE932", "The local ARP cache: IP ↔ MAC mappings learned by the OS.",
                "(system ARP cache)", "", false, "", "", false),
            new(ToolKind.RouteTable, "Route Table", "\uE823", "The IPv4 routing table with metrics and default route.",
                "(system routing table)", "", false, "", "", false),
            new(ToolKind.NetworkInterfaces, "Network Interfaces", "\uE839", "All adapters: IPs, MAC, MTU, gateways, DNS and traffic counters.",
                "(all adapters)", "", false, "", "", false),
            new(ToolKind.PublicIpInfo, "Public IP + GeoIP", "\uE946", "Your public IP, country, city, ISP and network owner.",
                "(auto-detect)", "", false, "Specific IP (optional)", "e.g. 8.8.8.8", false),
            new(ToolKind.MacLookup, "MAC Address Lookup", "\uE968", "Identifies the device manufacturer from the MAC OUI prefix.",
                "MAC address", "00:1A:11:22:33:44", true, "", "", false),
            new(ToolKind.HttpHeaders, "HTTP Header Checker", "\uE8F1", "Fetches a URL and shows status, timing and all response headers.",
                "URL", "https://1.1.1.1", true, "", "", false),
            new(ToolKind.SslCertificate, "SSL Certificate Checker", "\uE72E", "Inspects the TLS certificate chain, issuer and expiry of an HTTPS host.",
                "Host", "cloudflare.com", true, "Port (optional)", "443", false, "443"),
            new(ToolKind.SpeedTest, "Speed Test", "\uE9D5", "Download/upload measurement against speed.cloudflare.com (uses real data).",
                "(cloudflare endpoint)", "", false, "MB per direction (1-100)", "10", true, "10"),
            new(ToolKind.WiFiAnalyzer, "WiFi Analyzer", "\uE701", "Nearby access points: channel, band and signal; highlights channel overlap and recommends the least congested channel.",
                "(wireless survey)", "", false, "", "", false),
            new(ToolKind.WakeOnLan, "Wake-on-LAN", "\uE7C3", "Sends a magic packet to wake a sleeping device on the local network.",
                "MAC address", "00:1A:11:22:33:44", true, "Broadcast (optional)", "255.255.255.255", false, "255.255.255.255"),
            new(ToolKind.NtpCheck, "NTP Clock Check", "\uE823", "Compares this PC's clock with an NTP time server and reports the offset.",
                "NTP server", "pool.ntp.org", true, "", "", false),
            new(ToolKind.NatCheck, "NAT / CGNAT Check", "\uE946", "Detects direct connection, single NAT, double NAT or ISP carrier-grade NAT from the first hops towards the Internet.",
                "Trace target (optional)", "1.1.1.1", false, "", "", false),
        ];
        _selectedTool = Tools[0];
        Target = "1.1.1.1";
    }

    public IReadOnlyList<ToolDefinition> Tools { get; }

    [ObservableProperty] private ToolDefinition _selectedTool;
    [ObservableProperty] private string _target;
    [ObservableProperty] private string _detailInput;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Pick a tool, provide the input and press Run.";
    [ObservableProperty] private string _resultHeader = "";

    public bool IsNotBusy => !IsBusy;
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    public ObservableCollection<string> Output { get; } = [];

    partial void OnSelectedToolChanged(ToolDefinition value)
    {
        Target = value.Kind switch
        {
            ToolKind.Ping or ToolKind.Traceroute or ToolKind.ContinuousTraceroute or ToolKind.TcpPortChecker or ToolKind.HttpHeaders or ToolKind.SslCertificate => "1.1.1.1",
            ToolKind.DnsLookup => "cloudflare.com",
            ToolKind.ReverseDns => "1.1.1.1",
            ToolKind.Whois or ToolKind.SubnetCalculator or ToolKind.MacLookup => "",
            ToolKind.WakeOnLan => "",
            ToolKind.NtpCheck => "pool.ntp.org",
            ToolKind.NatCheck => "1.1.1.1",
            _ => ""
        };
        DetailInput = value.DetailDefault ?? "";
        ResultHeader = "";
        ClearOutput();
        StatusText = value.Description;
    }

    // Appends are coalesced: lines are buffered under a lock and flushed to the UI
    // collection in a single InvokeAsync hop, so a chatty tool (WHOIS, IP scan, port
    // sweep) no longer pays one synchronous dispatcher round-trip — and one full
    // ToolsPage text rebuild — per line. Output is only ever touched on the
    // dispatcher. A generation counter drops flushes queued before Output.Clear().
    private readonly List<string> _pendingLines = [];
    private readonly object _pendingLinesLock = new();
    private bool _flushScheduled;
    private int _outputGeneration;

    private void Append(string line)
    {
        int generation;
        lock (_pendingLinesLock)
        {
            generation = _outputGeneration;
            _pendingLines.Add(line);
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        _ = App.Current.Dispatcher.InvokeAsync(() => FlushPendingLines(generation));
    }

    private void FlushPendingLines(int generation)
    {
        List<string> lines;
        lock (_pendingLinesLock)
        {
            lines = [.. _pendingLines];
            _pendingLines.Clear();
            _flushScheduled = false;
        }
        if (generation != _outputGeneration) return; // output was cleared since these lines were queued
        foreach (var line in lines) Output.Add(line);
    }

    private void ClearOutput()
    {
        Output.Clear();
        lock (_pendingLinesLock)
        {
            _pendingLines.Clear();
            _outputGeneration++;
        }
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (IsBusy) return;
        var tool = SelectedTool;
        var s = _settings.Current;
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        var ct = _cancellation.Token;
        ClearOutput();
        _notifier.SetStatus($"Tool running: {tool.Name}…");
        StatusText = $"Running {tool.Name}…";
        try
        {
            ResultHeader = $"{tool.Name} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            switch (tool.Kind)
            {
                case ToolKind.Ping: await RunPingAsync(s, ct); break;
                case ToolKind.Traceroute: await RunTracerouteAsync(s, ct); break;
                case ToolKind.ContinuousTraceroute: await RunMtrAsync(s, ct); break;
                case ToolKind.DnsLookup: await RunDnsLookupAsync(s, ct); break;
                case ToolKind.ReverseDns: await RunReverseDnsAsync(ct); break;
                case ToolKind.TcpPortChecker: await RunPortsAsync(s, ct); break;
                case ToolKind.IpScanner: await RunIpScannerAsync(s, ct); break;
                case ToolKind.SubnetCalculator: RunSubnetCalculator(); break;
                case ToolKind.Whois: await RunWhoisAsync(ct); break;
                case ToolKind.ArpTable: RunArpTable(); break;
                case ToolKind.RouteTable: RunRouteTable(); break;
                case ToolKind.NetworkInterfaces: RunInterfaces(); break;
                case ToolKind.PublicIpInfo: await RunPublicIpAsync(ct); break;
                case ToolKind.MacLookup: RunMacLookup(); break;
                case ToolKind.HttpHeaders: await RunHttpHeadersAsync(s, ct); break;
                case ToolKind.SslCertificate: await RunSslAsync(s, ct); break;
                case ToolKind.SpeedTest: await RunSpeedTestAsync(s, ct); break;
                case ToolKind.WiFiAnalyzer: RunWiFiAnalyzer(); break;
                case ToolKind.WakeOnLan: await RunWakeOnLanAsync(ct); break;
                case ToolKind.NtpCheck: await RunNtpCheckAsync(ct); break;
                case ToolKind.NatCheck: await RunNatCheckAsync(ct); break;
                default: throw new InvalidOperationException("Unknown tool.");
            }
            StatusText = $"{tool.Name} finished.";
            _notifier.SetStatus($"{tool.Name} finished.");
        }
        catch (OperationCanceledException)
        {
            StatusText = $"{tool.Name} cancelled.";
            Append("[cancelled]");
        }
        catch (Exception ex)
        {
            StatusText = $"{tool.Name} failed: {ex.Message}";
            Append($"[error] {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cancellation?.Cancel();

    private string RequireTarget(string? label = null)
    {
        var value = (Target ?? "").Trim();
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{(label ?? "A target")} is required for this tool.");
        return value;
    }

    private async Task RunPingAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var count = Math.Clamp(int.TryParse(DetailInput, out var c) ? c : 4, 1, 20);
        Append($"Pinging {host} with {count} packet(s)…");
        var result = await _ping.PingAsync(host, count, s.PingTimeoutMs, s.PingIntervalMs, ct);
        foreach (var packet in result.Packets)
            Append(packet.Success
                ? $"  #{packet.Sequence}: reply from {packet.Address} in {packet.RoundTripMs:F1} ms"
                : $"  #{packet.Sequence}: {packet.Status}");
        var st = result.Statistics;
        Append($"  Sent {st.Sent}, received {st.Received}, loss {st.PacketLossPercent:F0}%");
        if (st.MinMs is not null)
            Append($"  min {st.MinMs:F1} / avg {st.AverageMs:F1} / max {st.MaxMs:F1} ms, jitter {st.JitterMs:F1} ms");
    }

    private async Task RunTracerouteAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var hops = Math.Clamp(int.TryParse(DetailInput, out var h) ? h : s.TraceMaxHops, 1, 30);
        Append($"Tracing route to {host}, max {hops} hops…");
        var result = await _trace.TraceAsync(host, hops, s.PingTimeoutMs, ct);
        foreach (var hop in result.Hops)
            Append(hop.TimedOut
                ? $"  {hop.Hop,2}: * * * (timeout)"
                : $"  {hop.Hop,2}: {hop.Address,-16} {hop.Hostname,-28} {hop.RttMs,7:F1} ms");
        Append($"  Family: {result.Family}, {result.Hops.Count(h => !h.TimedOut)} of {result.Hops.Count} hops responded");
    }

    private async Task RunMtrAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var cycles = Math.Clamp(int.TryParse(DetailInput, out var c) ? c : 20, 1, 200);
        Append($"MTR to {host}: up to {cycles} cycles, max {s.TraceMaxHops} hops — Cancel stops early…");
        var mtr = new ContinuousTracerouteService(_trace);
        mtr.CycleCompleted += (_, e) =>
        {
            if (e.Cycle % 5 == 0) PrintMtrTable(e.Hops, e.Cycle);
            else Append($"  cycle {e.Cycle}/{cycles}…");
        };
        mtr.Faulted += (_, ex) => Append($"  [warn] trace cycle failed ({ex.GetType().Name}) — continuing");
        try
        {
            var done = await mtr.RunAsync(host, s.TraceMaxHops, s.PingTimeoutMs, 0, cycles, ct);
            Append($"MTR finished: {done} cycle(s) completed.");
            PrintMtrTable(mtr.Accumulator.Snapshot(), done);
        }
        catch (OperationCanceledException)
        {
            PrintMtrTable(mtr.Accumulator.Snapshot(), null);
            throw;
        }
    }

    private void PrintMtrTable(IReadOnlyList<HopStatisticsSnapshot> hops, int? cycle)
    {
        Append(cycle is { } n ? $"  --- hop statistics after cycle {n} ---" : "  --- hop statistics (partial run) ---");
        Append($"  {"Hop",3}  {"Host",-28} {"Loss%",6} {"Sent",5} {"Last",8} {"Avg",8} {"Best",8} {"Worst",8}");
        foreach (var h in hops)
            Append($"  {h.Hop,3}  {(h.Address ?? "*") + (h.Hostname is null ? "" : $" ({h.Hostname})"),-28} {h.LossPercent,5:F1}% {h.Sent,5} {Ms(h.LastMs)} {Ms(h.AverageMs)} {Ms(h.MinMs)} {Ms(h.MaxMs)}");
        static string Ms(double? v) => v is { } x ? $"{x,8:F1}" : $"{"--",8}";
    }

    private async Task RunDnsLookupAsync(AppSettings s, CancellationToken ct)
    {
        var name = RequireTarget("A domain name");
        var type = (DetailInput ?? "A").Trim().ToUpperInvariant();
        if (type.Contains(' ')) type = type.Split(' ')[0];
        var resolver = s.DnsResolvers.FirstOrDefault(r => !r.Equals("System", StringComparison.OrdinalIgnoreCase));
        Append($"Resolving {name} ({type}) via {resolver ?? "system"} (cached by the DNS cache)…");
        var answer = await _dnsCache.QueryAsync(_dns, name, type, resolver, s.DnsTimeoutMs, ct);
        Append($"  Resolver: {answer.Resolver} · {(answer.Success ? "SUCCESS" : "FAILED")} · {answer.ElapsedMs:F0} ms (cache hits {_dnsCache.Hits}/{_dnsCache.Hits + _dnsCache.Misses})");
        foreach (var a in answer.Answers) Append($"  {a}");
        if (answer.Error is not null) Append($"  Error: {answer.Error}");
    }

    private async Task RunReverseDnsAsync(CancellationToken ct)
    {
        var host = RequireTarget("An IP address");
        if (!IPAddress.TryParse(host, out var ip)) throw new InvalidOperationException($"'{host}' is not a valid IP address.");
        Append($"Reverse lookup for {ip}…");
        var name = await _dns.ReverseLookupAsync(ip, ct);
        Append(name is null ? "  No PTR record found for this address." : $"  {name}");
    }

    private async Task RunPortsAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var ports = ParsePortList(DetailInput, out var error);
        if (ports.Count == 0) throw new InvalidOperationException(error ?? "Enter at least one port, e.g. 443, 8080-8082.");
        Append($"Checking {ports.Count} port(s) on {host}…");
        var results = await _ports.ScanAsync(host, ports, Math.Max(s.PingTimeoutMs, 1000), 16, ct);
        foreach (var r in results)
            Append($"  {r.Port,-6} {r.State,-8} {r.Service,-18} {r.ElapsedMs,7:F0} ms");
        Append($"  {results.Count(p => p.State == PortState.Open)} open / {results.Count} checked");
    }

    private static List<int> ParsePortList(string? input, out string? error)
    {
        error = null;
        var ports = new SortedSet<int>();
        if (string.IsNullOrWhiteSpace(input)) { error = "Enter at least one port."; return []; }
        foreach (var part in input.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-');
            if (range.Length == 2 && int.TryParse(range[0], out var lo) && int.TryParse(range[1], out var hi))
            {
                if (lo is < 1 or > 65535 || hi is < 1 or > 65535 || lo > hi) { error = $"'{part}' is not a valid port range."; return []; }
                for (var p = lo; p <= hi && ports.Count < 256; p++) ports.Add(p);
            }
            else if (int.TryParse(part, out var single))
            {
                if (single is < 1 or > 65535) { error = $"'{single}' is not a valid port."; return []; }
                ports.Add(single);
            }
            else { error = $"'{part}' is not a valid port or range."; return []; }
        }
        return [.. ports];
    }

    private async Task RunIpScannerAsync(AppSettings s, CancellationToken ct)
    {
        Append("Scanning the local /24 subnet (bounded, safe concurrency)…");
        var hosts = await _lan.DiscoverAsync(Math.Min(s.PingTimeoutMs, 800), 32, ct);
        var responded = hosts.Where(h => h.Responded).ToList();
        foreach (var host in responded)
            Append($"  {host.Address,-16} {host.Hostname ?? "-",-24} {host.MacAddress ?? "-",-18} {host.LatencyMs?.ToString("F0") ?? "-"} ms");
        Append($"  {responded.Count} device(s) responded of {hosts.Count} candidate(s)");
        var gateway = _inventory.GetDefaultGateway();
        if (gateway is not null) Append($"  Default gateway: {gateway}");
    }

    private void RunSubnetCalculator()
    {
        var input = RequireTarget("An address in CIDR form");
        if (!SubnetCalculator.TryParse(input, out var info, out var error))
            throw new InvalidOperationException(error);
        Append($"  Address        : {info!.IpAddress}/{info.PrefixLength}");
        Append($"  Network        : {info.NetworkAddress}");
        Append($"  Broadcast      : {info.BroadcastAddress}");
        Append($"  Usable hosts   : {info.FirstUsableHost} – {info.LastUsableHost}  ({info.UsableHosts:N0} hosts)");
        Append($"  Subnet mask    : {info.SubnetMask}  (wildcard {info.WildcardMask})");
        Append($"  Total addresses: {info.TotalAddresses:N0}");
        Append($"  Class / scope  : {info.AddressClass} · {info.Scope}");

        if (!string.IsNullOrWhiteSpace(DetailInput) && int.TryParse(DetailInput.Trim(), out var split))
        {
            if (!SubnetCalculator.TrySplit(input, split, out var subnets, out var splitError))
                throw new InvalidOperationException(splitError);
            Append($"  Split into /{split} — {subnets.Count} subnet(s):");
            foreach (var sub in subnets.Take(64))
                Append($"    {sub.NetworkAddress}/{sub.PrefixLength}  hosts {sub.FirstUsableHost} – {sub.LastUsableHost}");
            if (subnets.Count > 64) Append($"    … and {subnets.Count - 64} more");
        }
    }

    private async Task RunWhoisAsync(CancellationToken ct)
    {
        var domain = RequireTarget("A domain name");
        Append($"WHOIS lookup for {domain} (IANA → registrar referral)…");
        var result = await _whois.QueryAsync(domain, 8000, ct);
        if (!string.IsNullOrEmpty(result.Server)) Append($"  Server: {result.Server}");
        if (result.Registrar is not null) Append($"  Registrar: {result.Registrar}");
        if (result.CreationDate is not null) Append($"  Created: {result.CreationDate}");
        if (result.ExpirationDate is not null) Append($"  Expires: {result.ExpirationDate}");
        if (result.NameServers.Count > 0)
        {
            Append("  Name servers:");
            foreach (var ns in result.NameServers) Append($"    {ns}");
        }
        if (result.Error is not null) Append($"  {result.Error}");
        var trimmed = result.RawText.Length > 4000 ? result.RawText[..4000] + "\n  … (truncated)" : result.RawText;
        Append("--- raw WHOIS response ---");
        foreach (var line in trimmed.Split('\n')) Append("  " + line.TrimEnd());
    }

    private void RunArpTable()
    {
        var inventory = _inventory.CollectLocal(includeWifi: false);
        Append("ARP cache (IP ↔ MAC):");
        if (inventory.Neighbors.Count == 0) { Append("  (empty — ping some hosts first)"); return; }
        foreach (var n in inventory.Neighbors)
        {
            var vendor = n.MacAddress is null ? "" : " · " + (MacVendorService.Lookup(n.MacAddress).Vendor ?? "unknown vendor");
            Append($"  {n.Address,-16} {n.MacAddress ?? "-",-18} {n.State ?? "-",-10}{vendor}");
        }
        Append($"  {inventory.Neighbors.Count} entr(ies)");
    }

    private void RunRouteTable()
    {
        var inventory = _inventory.CollectLocal(includeWifi: false);
        Append("IPv4 routing table (destination / mask → gateway, metric):");
        foreach (var r in inventory.Routes)
            Append($"  {r.Destination,-16} {r.Mask,-16} via {r.Gateway,-16} if {r.Interface,-12} metric {r.Metric?.ToString() ?? "-"}");
        Append($"  {inventory.Routes.Count} route(s)");
    }

    private void RunInterfaces()
    {
        var inventory = _inventory.CollectLocal(includeWifi: true);
        Append("Network adapters:");
        foreach (var a in inventory.Adapters)
        {
            Append($"  [{a.Status}] {a.Name} — {a.Type} ({a.Description})");
            Append($"     MAC: {a.MacAddress ?? "-"} · MTU: {a.Mtu?.ToString() ?? "-"}");
            Append($"     IPv4: {string.Join(", ", a.IPv4.Count > 0 ? a.IPv4 : ["-"])}");
            Append($"     IPv6: {string.Join(", ", a.IPv6.Count > 0 ? a.IPv6 : ["-"])}");
            Append($"     Gateway: {string.Join(", ", a.Gateways.Count > 0 ? a.Gateways : ["-"])} · DNS: {string.Join(", ", a.DnsServers.Take(3))}");
            if (a.BytesReceived is not null)
                Append($"     Traffic: ↓ {a.BytesReceived / 1024.0 / 1024.0:F1} MB · ↑ {a.BytesSent / 1024.0 / 1024.0:F1} MB");
        }
        if (inventory.WiFi is { State: not null } wifi && wifi.State != "Not Available")
            Append($"  Wi-Fi: SSID {wifi.Ssid ?? "-"} · signal {wifi.Signal ?? "-"} · channel {wifi.Channel ?? "-"} · {wifi.LinkSpeed ?? "-"}");
    }

    private async Task RunPublicIpAsync(CancellationToken ct)
    {
        string? specific = null;
        if (!string.IsNullOrWhiteSpace((DetailInput ?? "").Trim())) specific = DetailInput.Trim();
        string publicIp;
        if (specific is not null)
        {
            publicIp = specific;
            Append($"Looking up the provided address {specific}…");
        }
        else
        {
            Append("Detecting the public IP address…");
            var publicIpResult = await _inventory.GetPublicIpAsync(ct);
            var (ip, error) = (publicIpResult.PublicIp, publicIpResult.Error);
            if (ip is null) throw new InvalidOperationException("Could not detect the public IP: " + error);
            publicIp = ip;
            Append($"  Public IP: {ip}");
        }
        var geo = await _geoIp.QueryAsync(publicIp, ct);
        if (geo.Error is not null) { Append($"  Geolocation: {geo.Error}"); return; }
        Append($"  Country    : {geo.Country} ({geo.CountryCode})");
        Append($"  Region/City: {geo.Region} / {geo.City}");
        Append($"  Timezone   : {geo.Timezone}");
        Append($"  ISP        : {geo.Isp}");
        Append($"  Org/AS     : {geo.Organization} · {geo.AsNumber}");
        if (geo.Latitude is not null) Append($"  Coordinates: {geo.Latitude:F3}, {geo.Longitude:F3}");
    }

    private void RunMacLookup()
    {
        var mac = RequireTarget("A MAC address");
        var info = MacVendorService.Lookup(mac);
        Append($"  MAC    : {info.MacAddress}");
        Append($"  OUI    : {info.Oui}");
        Append($"  Vendor : {info.Vendor ?? "unknown (offline table)"}");
        Append($"  Source : {info.Source}");
    }

    private async Task RunHttpHeadersAsync(AppSettings s, CancellationToken ct)
    {
        var url = RequireTarget("A URL");
        Append($"Probing {url}…");
        var probe = await _http.ProbeAsync(url, s.HttpTimeoutMs, ct);
        Append($"  Status: {(probe.Success ? "OK " : "FAIL ")}{probe.StatusCode?.ToString() ?? "-"} {probe.ReasonPhrase ?? ""}");
        Append($"  Timing: DNS {probe.DnsMs:F0} ms · TCP {probe.TcpMs:F0} ms · TLS {probe.TlsMs:F0} ms · total {probe.TotalMs:F0} ms");
        Append($"  Body received: {probe.ResponseBytes / 1024.0:F1} KB");
        Append("  Response headers:");
        foreach (var (key, value) in probe.Headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
            Append($"    {key}: {(value.Length > 160 ? value[..160] + "…" : value)}");
    }

    private async Task RunSslAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget("A host name");
        var port = string.IsNullOrWhiteSpace(DetailInput) ? 443 : Math.Clamp(int.TryParse(DetailInput, out var p) ? p : 443, 1, 65535);
        Append($"Inspecting the TLS certificate of {host}:{port}…");
        var cert = await _http.CheckCertificateAsync(host, port, Math.Max(s.HttpTimeoutMs, 4000), ct);
        if (cert.Error is not null && !cert.Success) { Append($"  Error: {cert.Error}"); return; }
        Append($"  TLS version : {cert.TlsVersion ?? "-"}");
        Append($"  Subject     : {cert.Subject ?? "-"}");
        Append($"  Issuer      : {cert.Issuer ?? "-"}");
        if (cert.NotBefore is not null) Append($"  Valid from  : {cert.NotBefore:yyyy-MM-dd}");
        if (cert.NotAfter is not null) Append($"  Valid until : {cert.NotAfter:yyyy-MM-dd} ({cert.DaysRemaining} day(s) remaining)");
        Append($"  Status      : {(cert.DaysRemaining is > 0 ? "VALID" : "EXPIRED / INVALID")}");
        if (cert.ChainSubjects.Count > 0)
        {
            Append("  Chain:");
            foreach (var subject in cert.ChainSubjects) Append($"    {subject}");
        }
    }

    private async Task RunSpeedTestAsync(AppSettings s, CancellationToken ct)
    {
        var mb = Math.Clamp(int.TryParse(DetailInput, out var m) ? m : s.BandwidthMb, 1, 100);
        Append($"Running a {mb} MB per-direction speed test against speed.cloudflare.com…");
        var result = await _bandwidth.RunAsync(mb, ct);
        if (result.Error is not null && result.DownloadMbps is null && result.UploadMbps is null)
            throw new InvalidOperationException(result.Error);
        Append($"  Download: {result.DownloadMbps?.ToString("F1") ?? "-"} Mbps ({result.DownloadBytes / 1024.0 / 1024.0:F1} MB in {result.DownloadSeconds:F1} s)");
        Append($"  Upload  : {result.UploadMbps?.ToString("F1") ?? "-"} Mbps ({result.UploadBytes / 1024.0 / 1024.0:F1} MB in {result.UploadSeconds:F1} s)");
        if (result.StabilityPercent is not null) Append($"  Stability: {result.StabilityPercent:F0}%");
        Append($"  Endpoint: {result.Endpoint}");
    }

    private void RunWiFiAnalyzer()
    {
        var inventory = _inventory.CollectLocal(includeWifi: true);
        if (inventory.WiFi is { } current && current.State == "connected" && current.Ssid is not null)
        {
            Append("Current connection:");
            Append($"  SSID {current.Ssid} · BSSID {current.Bssid ?? "-"} · channel {current.Channel ?? "-"} · signal {current.Signal ?? "-"} · {current.LinkSpeed ?? "-"}");
        }
        Append("Nearby access points (strongest first):");
        var networks = _wifiSurvey.Survey().OrderByDescending(n => n.SignalPercent ?? 0).ToList();
        if (networks.Count == 0) { Append("  No wireless networks found (no adapter or not on Windows)."); return; }
        foreach (var n in networks)
            Append($"  {n.Ssid,-26} {n.Bssid,-18} ch {n.Channel?.ToString() ?? "-",3} {n.Band,-7} {n.SignalPercent?.ToString(),3}%  {n.Authentication ?? ""}");
        var channelGroups = networks.Where(n => n.Channel is not null).GroupBy(n => n.Channel)
            .Where(g => g.Count() > 1).OrderByDescending(g => g.Count()).ToList();
        if (channelGroups.Count > 0)
        {
            Append("Channel overlap (potential interference):");
            foreach (var group in channelGroups.Take(6))
                Append($"  Channel {group.Key}: {group.Count()} network(s) share this channel");
        }
        else Append("No channel overlap detected among the visible networks.");
        Append($"  {networks.Count} network(s) visible");
        var advice = WiFiChannelAdvisor.Advise(networks);
        if (advice.Count > 0)
        {
            Append("Recommended channels (least congested):");
            foreach (var a in advice)
                Append($"  {a.Band}: channel {a.Channel} — {a.Reason}");
        }
    }

    private async Task RunWakeOnLanAsync(CancellationToken ct)
    {
        var broadcast = string.IsNullOrWhiteSpace(DetailInput) ? "255.255.255.255" : DetailInput.Trim();
        Append($"Sending magic packet to {Target.Trim()} via {broadcast}:9 …");
        var sentTo = await _wakeOnLan.SendAsync(Target.Trim(), broadcast, 9, ct);
        Append($"Magic packet sent to {sentTo}. If the device supports Wake-on-LAN and it is enabled in its firmware/OS, it should power on within a few seconds.");
    }

    private async Task RunNtpCheckAsync(CancellationToken ct)
    {
        var server = string.IsNullOrWhiteSpace(Target) ? "pool.ntp.org" : Target.Trim();
        Append($"Querying {server} (UDP/123) …");
        var result = await _ntp.CheckAsync(server, 3000, ct);
        var direction = result.OffsetMs >= 0 ? "ahead of" : "behind";
        Append($"Server time: {result.ServerTime.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}");
        Append($"Clock offset: {result.OffsetMs:F1} ms (this PC is {direction} the server by {Math.Abs(result.OffsetMs):F1} ms)");
        Append($"Round trip: {result.RoundTripMs:F1} ms");
        Append(Math.Abs(result.OffsetMs) <= 1000
            ? "Verdict: the clock is in good agreement with the time server."
            : "Verdict: the clock differs noticeably — check the Windows time service and timezone.");
    }

    private async Task RunNatCheckAsync(CancellationToken ct)
    {
        var target = string.IsNullOrWhiteSpace(Target) ? "1.1.1.1" : Target.Trim();
        Append($"Tracing the first hops towards {target} …");
        var trace = await _trace.TraceAsync(target, 5, 2000, ct);
        foreach (var hop in trace.Hops)
            Append($"  Hop {hop.Hop}: {hop.Address ?? "(no reply)"}{(hop.TimedOut ? " — timed out" : "")}");
        var (publicIp, _) = await _inventory.GetPublicIpAsync(ct);
        var analysis = NatAnalyzer.Classify(trace.Hops.Select(h => h.Address).ToList(), publicIp);
        Append($"Verdict: {analysis.Kind}");
        Append(analysis.Summary);
        foreach (var line in analysis.Evidence)
            Append($"  · {line}");
    }

    /// <summary>Saves the tool output as TXT/JSON into Exports/Test_…/Network/.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Output.Count == 0)
        {
            _notifier.ShowToast("Run a tool first, then export its output.", "Warning");
            return;
        }
        try
        {
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var section = OutputPaths.EnsureSection(run, ExportSection.Network);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var name = $"{SelectedTool.Kind}_{stamp}";
            var txtFile = Path.Combine(section, name + ".txt");
            await File.WriteAllTextAsync(txtFile, string.Join(Environment.NewLine, Output), Encoding.UTF8);
            var jsonFile = Path.Combine(section, name + ".json");
            await File.WriteAllTextAsync(jsonFile, JsonSerializer.Serialize(new
            {
                tool = SelectedTool.Name, generatedAt = DateTime.Now, target = Target,
                detail = DetailInput, resultHeader = ResultHeader, lines = Output
            }, new JsonSerializerOptions { WriteIndented = true }));
            OutputPaths.WriteRunManifest(run, $"Tools output: {SelectedTool.Name} (Network section)", AppVersion.Value);
            _notifier.ShowToast($"Tool output exported:\n{OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)}", "Good");
            OutputPaths.Reveal(run);
        }
        catch (Exception ex)
        {
            _notifier.ShowToast("Export failed: " + ex.Message, "Critical");
        }
    }
}
