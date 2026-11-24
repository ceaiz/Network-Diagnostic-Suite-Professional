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
using NetworkDiagnostic.Infrastructure.Plugins;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.ViewModels;

public enum ToolKind
{
    Ping, Traceroute, DnsLookup, ReverseDns, TcpPortChecker, IpScanner, SubnetCalculator,
    Whois, ArpTable, RouteTable, NetworkInterfaces, PublicIpInfo, MacLookup, HttpHeaders,
    SslCertificate, SpeedTest, WiFiAnalyzer, ContinuousTraceroute,
    WakeOnLan, NtpCheck, NatCheck,
    LanDiscovery, InternetSpeedTest, SnmpPoll, PacketCapture, Plugins,
    Bufferbloat, DnsApply
}

public sealed record ToolDefinition(ToolKind Kind, string Name, string Glyph, string Description,
    string TargetLabel, string TargetPlaceholder, bool NeedsTarget,
    string DetailLabel, string DetailPlaceholder, bool NeedsDetail, string? DetailDefault = null);

public sealed partial class ToolsViewModel : ObservableObject, IDisposable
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
    private readonly LanDiscoveryService _discovery;
    private readonly SpeedTestService _speedTest;
    private readonly SnmpMonitorService _snmp;
    private readonly PacketCaptureService _capture;
    private readonly HistoryTrendRepository _history;
    private readonly IEventRecorder _eventRecorder;
    private CancellationTokenSource? _cancellation;

    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    // v2.4.0 (Phase 0, CA1001): the view model owns its run CTS. It is a DI
    // singleton, so the container disposes it at shutdown; an in-flight run
    // is cancelled first.
    public void Dispose()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public ToolsViewModel(IPingService ping, ITracerouteService trace, IDnsService dns, DnsCache dnsCache,
        ITcpPortService ports, ILanDiscoveryService lan, IHttpProbeService http, IBandwidthTestService bandwidth,
        NetworkInventoryService inventory, GeoIpService geoIp, WhoisService whois,
        WiFiSurveyService wifiSurvey, WakeOnLanService wakeOnLan, NtpService ntp,
        ISettingsService settings, IUiNotifier notifier,
        LanDiscoveryService discovery, SpeedTestService speedTest, SnmpMonitorService snmp,
        PacketCaptureService capture, HistoryTrendRepository history, IEventRecorder eventRecorder)
    {
        _discovery = discovery; _speedTest = speedTest; _snmp = snmp; _capture = capture;
        _history = history; _eventRecorder = eventRecorder;
        _ping = ping; _trace = trace; _dns = dns; _dnsCache = dnsCache; _ports = ports; _lan = lan; _http = http;
        _bandwidth = bandwidth; _inventory = inventory; _geoIp = geoIp; _whois = whois;
        _wifiSurvey = wifiSurvey; _wakeOnLan = wakeOnLan; _ntp = ntp;
        _settings = settings; _notifier = notifier;
        Tools =
        [
            new(ToolKind.Ping, L("Str.Tools.Catalog.Ping.Name", "Ping Test"), "\uE721", L("Str.Tools.Catalog.Ping.Desc", "ICMP echo to a host with per-packet results and statistics."),
                L("Str.Tools.Label.HostOrIp", "Host or IP"), "1.1.1.1", true, L("Str.Tools.Label.PacketCount", "Packet count (1-20)"), "4", true, "4"),
            new(ToolKind.Traceroute, L("Str.Tools.Catalog.Traceroute.Name", "Traceroute"), "\uE9F5", L("Str.Tools.Catalog.Traceroute.Desc", "Shows the hops packets take to the destination (ICMP TTL expiry)."),
                L("Str.Tools.Label.HostOrIp", "Host or IP"), "1.1.1.1", true, L("Str.Tools.Label.MaxHops", "Max hops (1-30)"), "20", true, "20"),
            new(ToolKind.ContinuousTraceroute, L("Str.Tools.Catalog.ContinuousTraceroute.Name", "MTR (Continuous Traceroute)"), "\uE895", L("Str.Tools.Catalog.ContinuousTraceroute.Desc", "Repeats the trace and accumulates per-hop loss and latency statistics (MTR-style). Cancel stops early; the table prints every 5 cycles and at the end."),
                L("Str.Tools.Label.HostOrIp", "Host or IP"), "1.1.1.1", true, L("Str.Tools.Label.Cycles", "Cycles (1-200)"), "20", true, "20"),
            new(ToolKind.DnsLookup, L("Str.Tools.Catalog.DnsLookup.Name", "DNS Lookup"), "\uE704", L("Str.Tools.Catalog.DnsLookup.Desc", "Full DNS wire query: A, AAAA, MX, TXT, NS, CNAME, PTR with any resolver."),
                L("Str.Tools.Label.DomainName", "Domain name"), "cloudflare.com", true, L("Str.Tools.Label.RecordType", "Record type"), "A / AAAA / MX / TXT / NS / CNAME / PTR", true, "A"),
            new(ToolKind.ReverseDns, L("Str.Tools.Catalog.ReverseDns.Name", "Reverse DNS"), "\uE8CB", L("Str.Tools.Catalog.ReverseDns.Desc", "Resolves an IP address back to its host name (PTR)."),
                L("Str.Tools.Label.IpAddress", "IP address"), "1.1.1.1", true, "", "", false),
            new(ToolKind.TcpPortChecker, L("Str.Tools.Catalog.TcpPortChecker.Name", "TCP Port Checker"), "\uE8EA", L("Str.Tools.Catalog.TcpPortChecker.Desc", "Tests whether TCP ports are open, closed or filtered."),
                L("Str.Tools.Label.HostOrIp", "Host or IP"), "1.1.1.1", true, L("Str.Tools.Label.PortsList", "Ports (list or range)"), "443, 80, 8080-8082", true, "443, 80, 8080-8082"),
            new(ToolKind.IpScanner, L("Str.Tools.Catalog.IpScanner.Name", "IP Scanner"), "\uE809", L("Str.Tools.Catalog.IpScanner.Desc", "Ping sweep of the local /24 subnet with MAC and hostname enrichment."),
                L("Str.Tools.Label.LocalSubnet", "(local subnet)"), "", false, "", "", false),
            new(ToolKind.SubnetCalculator, L("Str.Tools.Catalog.SubnetCalculator.Name", "Subnet Calculator"), "\uE965", L("Str.Tools.Catalog.SubnetCalculator.Desc", "Network, broadcast, host range, mask, class and scope for any IPv4 CIDR."),
                L("Str.Tools.Label.CidrOrMask", "Address/prefix or mask"), "192.168.1.10/24", true, L("Str.Tools.Label.SplitPrefix", "Split prefix (optional)"), L("Str.Tools.Label.SplitPlaceholder", "e.g. 26 to split into subnets"), false),
            new(ToolKind.Whois, L("Str.Tools.Catalog.Whois.Name", "WHOIS Lookup"), "\uE8A5", L("Str.Tools.Catalog.Whois.Desc", "Domain ownership: registrar, dates and name servers (RFC 3912 over TCP/43)."),
                L("Str.Tools.Label.Domain", "Domain"), "example.com", true, "", "", false),
            new(ToolKind.ArpTable, L("Str.Tools.Catalog.ArpTable.Name", "ARP Table"), "\uE932", L("Str.Tools.Catalog.ArpTable.Desc", "The local ARP cache: IP ↔ MAC mappings learned by the OS."),
                L("Str.Tools.Label.SystemArpCache", "(system ARP cache)"), "", false, "", "", false),
            new(ToolKind.RouteTable, L("Str.Tools.Catalog.RouteTable.Name", "Route Table"), "\uE823", L("Str.Tools.Catalog.RouteTable.Desc", "The IPv4 routing table with metrics and default route."),
                L("Str.Tools.Label.SystemRoutingTable", "(system routing table)"), "", false, "", "", false),
            new(ToolKind.NetworkInterfaces, L("Str.Tools.Catalog.NetworkInterfaces.Name", "Network Interfaces"), "\uE839", L("Str.Tools.Catalog.NetworkInterfaces.Desc", "All adapters: IPs, MAC, MTU, gateways, DNS and traffic counters."),
                L("Str.Tools.Label.AllAdapters", "(all adapters)"), "", false, "", "", false),
            new(ToolKind.PublicIpInfo, L("Str.Tools.Catalog.PublicIpInfo.Name", "Public IP + GeoIP"), "\uE946", L("Str.Tools.Catalog.PublicIpInfo.Desc", "Your public IP, country, city, ISP and network owner."),
                L("Str.Tools.Label.AutoDetect", "(auto-detect)"), "", false, L("Str.Tools.Label.SpecificIp", "Specific IP (optional)"), "e.g. 8.8.8.8", false),
            new(ToolKind.MacLookup, L("Str.Tools.Catalog.MacLookup.Name", "MAC Address Lookup"), "\uE968", L("Str.Tools.Catalog.MacLookup.Desc", "Identifies the device manufacturer from the MAC OUI prefix."),
                L("Str.Tools.Label.MacAddress", "MAC address"), "00:1A:11:22:33:44", true, "", "", false),
            new(ToolKind.HttpHeaders, L("Str.Tools.Catalog.HttpHeaders.Name", "HTTP Header Checker"), "\uE8F1", L("Str.Tools.Catalog.HttpHeaders.Desc", "Fetches a URL and shows status, timing and all response headers."),
                L("Str.Tools.Label.Url", "URL"), "https://1.1.1.1", true, "", "", false),
            new(ToolKind.SslCertificate, L("Str.Tools.Catalog.SslCertificate.Name", "SSL Certificate Checker"), "\uE72E", L("Str.Tools.Catalog.SslCertificate.Desc", "Inspects the TLS certificate chain, issuer and expiry of an HTTPS host."),
                L("Str.Tools.Label.Host", "Host"), "cloudflare.com", true, L("Str.Tools.Label.PortOptional", "Port (optional)"), "443", false, "443"),
            new(ToolKind.SpeedTest, L("Str.Tools.Catalog.SpeedTest.Name", "Speed Test"), "\uE9D5", L("Str.Tools.Catalog.SpeedTest.Desc", "Download/upload measurement against speed.cloudflare.com (uses real data)."),
                L("Str.Tools.Label.CloudflareEndpoint", "(cloudflare endpoint)"), "", false, L("Str.Tools.Label.MbPerDirection", "MB per direction (1-100)"), "10", true, "10"),
            new(ToolKind.WiFiAnalyzer, L("Str.Tools.Catalog.WiFiAnalyzer.Name", "WiFi Analyzer"), "\uE701", L("Str.Tools.Catalog.WiFiAnalyzer.Desc", "Nearby access points: channel, band and signal; highlights channel overlap and recommends the least congested channel."),
                L("Str.Tools.Label.WirelessSurvey", "(wireless survey)"), "", false, "", "", false),
            new(ToolKind.WakeOnLan, L("Str.Tools.Catalog.WakeOnLan.Name", "Wake-on-LAN"), "\uE7C3", L("Str.Tools.Catalog.WakeOnLan.Desc", "Sends a magic packet to wake a sleeping device on the local network."),
                L("Str.Tools.Label.MacAddress", "MAC address"), "00:1A:11:22:33:44", true, L("Str.Tools.Label.BroadcastOptional", "Broadcast (optional)"), "255.255.255.255", false, "255.255.255.255"),
            new(ToolKind.NtpCheck, L("Str.Tools.Catalog.NtpCheck.Name", "NTP Clock Check"), "\uE823", L("Str.Tools.Catalog.NtpCheck.Desc", "Compares this PC's clock with an NTP time server and reports the offset."),
                L("Str.Tools.Label.NtpServer", "NTP server"), "pool.ntp.org", true, "", "", false),
            new(ToolKind.NatCheck, L("Str.Tools.Catalog.NatCheck.Name", "NAT / CGNAT Check"), "\uE946", L("Str.Tools.Catalog.NatCheck.Desc", "Detects direct connection, single NAT, double NAT or ISP carrier-grade NAT from the first hops towards the Internet."),
                L("Str.Tools.Label.TraceTargetOptional", "Trace target (optional)"), "1.1.1.1", false, "", "", false),
            new(ToolKind.LanDiscovery, L("Str.Tools.Catalog.LanDiscovery.Name", "LAN Discovery"), "\uE968", L("Str.Tools.Catalog.LanDiscovery.Desc", "Scans the local subnet (or the CIDR in the detail field / Settings) and diffs the result against the known-device baseline; first scan establishes the baseline, later scans flag [NEW] devices."),
                L("Str.Tools.Label.LocalSubnet", "(local subnet)"), "", false, L("Str.Tools.Label.SubnetOverride", "Subnet override CIDR (optional)"), "e.g. 192.168.1.0/24", false),
            new(ToolKind.InternetSpeedTest, L("Str.Tools.Catalog.InternetSpeedTest.Name", "Internet Speed Test (v2)"), "\uE9D5", L("Str.Tools.Catalog.InternetSpeedTest.Desc", "Built-in speed test against the configured endpoints (Settings → Speed test; Cloudflare by default): latency, download, upload. Results go to the service history and the SQLite store."),
                L("Str.Tools.Label.ConfiguredEndpoint", "(configured endpoint)"), "", false, "", "", false),
            new(ToolKind.SnmpPoll, L("Str.Tools.Catalog.SnmpPoll.Name", "SNMP Poll"), "\uE7F4", L("Str.Tools.Catalog.SnmpPoll.Desc", "Polls every SNMP device configured in Settings (SNMP v2c): reachability, sysName, uptime and interface up/down counts."),
                L("Str.Tools.Label.DevicesFromSettings", "(devices from Settings)"), "", false, "", "", false),
            new(ToolKind.PacketCapture, L("Str.Tools.Catalog.PacketCapture.Name", "Packet Capture"), "\uE8EA", L("Str.Tools.Catalog.PacketCapture.Desc", "Bounded packet capture to a .pcap file in the Exports folder (SharpPcap when a driver is present, raw-socket fallback on Windows). Detail: seconds,packets."),
                L("Str.Tools.Label.InterfaceIp", "Interface IP"), "192.168.1.10", true, L("Str.Tools.Label.SecondsPackets", "Seconds,Packets (bounded)"), "10,1000", true, "10,1000"),
            new(ToolKind.Plugins, L("Str.Tools.Catalog.Plugins.Name", "Plugins"), "\uE943", L("Str.Tools.Catalog.Plugins.Desc", "User plugin tools from the plugins folder. Run with an empty detail field lists the discovered plugins; enter a plugin id in the detail field to run it (the target field becomes its {target} argument). Gates (master switch + manifest enabled) surface as result text."),
                L("Str.Tools.Label.PluginTarget", "Target (optional, {target})"), "", false, L("Str.Tools.Label.PluginId", "Plugin id (blank = list)"), L("Str.Tools.Label.PluginIdPlaceholder", "plugin id"), false),
            new(ToolKind.Bufferbloat, L("Str.Tools.Catalog.Bufferbloat.Name", "Bufferbloat Test"), "\uE9D5", L("Str.Tools.Catalog.Bufferbloat.Desc", "Latency under load (v2.1.0): measures ping idle, then while a download and an upload saturate the link, and grades the increase A+ to F. Uses the configured speed-test endpoints (Cloudflare by default) and real data, like the speed test."),
                L("Str.Tools.Label.ConfiguredEndpoint", "(configured endpoint)"), "", false, "", "", false),
            new(ToolKind.DnsApply, L("Str.Tools.Catalog.DnsApply.Name", "Apply System DNS"), "\uE704", L("Str.Tools.Catalog.DnsApply.Desc", "One-click system DNS (v2.1.0, Windows): set the active adapter's DNS to a known resolver — target is a catalog name (Shecan, Electro, Radar, Cloudflare, Google, Quad9) or comma-separated IPs — or 'auto' to restore DHCP-assigned DNS. Needs the app running as administrator; the result says so when Windows refuses."),
                L("Str.Tools.Label.ResolverNameOrIps", "Resolver name or IPs, or auto"), "Shecan", true, "", "", false),
        ];
        _selectedTool = Tools[0];
        Target = "1.1.1.1";
    }

    /// <summary>Catalogue text lookup (v2.3.0 round 3): tool names,
    /// descriptions and field labels resolve through the string dictionaries
    /// when the catalogue is built, with the English text as fallback.</summary>
    private static string L(string key, string fallback) => LocalizationService.Get(key, fallback);

    public IReadOnlyList<ToolDefinition> Tools { get; }

    [ObservableProperty] private ToolDefinition _selectedTool;
    [ObservableProperty] private string _target;
    [ObservableProperty] private string _detailInput = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = LocalizationService.Get("Str.Vm.Tools.InitialStatus", "Pick a tool, provide the input and press Run.");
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
            ToolKind.PacketCapture => "",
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
        // v2.5 audit fix: cap the visible output — a long port sweep or IP
        // scan used to grow the collection (and the page's text) without
        // bound for the whole run. Oldest lines are dropped past the cap.
        const int maxOutputLines = 2000;
        while (Output.Count > maxOutputLines) Output.RemoveAt(0);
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
        _notifier.SetStatus(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Running", "Tool running: {0}…"), tool.Name));
        StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.StatusRunning", "Running {0}…"), tool.Name);
        try
        {
            ResultHeader = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.ResultHeader", "{0} — {1}"), tool.Name, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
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
                // v2.5 audit fix: the synchronous inventory tools ran on the
                // UI thread (CollectLocal shells out / queries WMI); they only
                // touch Append (dispatcher-safe), so run them on the pool.
                case ToolKind.ArpTable: await Task.Run(RunArpTable, ct); break;
                case ToolKind.RouteTable: await Task.Run(RunRouteTable, ct); break;
                case ToolKind.NetworkInterfaces: await Task.Run(RunInterfaces, ct); break;
                case ToolKind.PublicIpInfo: await RunPublicIpAsync(ct); break;
                case ToolKind.MacLookup: RunMacLookup(); break;
                case ToolKind.HttpHeaders: await RunHttpHeadersAsync(s, ct); break;
                case ToolKind.SslCertificate: await RunSslAsync(s, ct); break;
                case ToolKind.SpeedTest: await RunSpeedTestAsync(s, ct); break;
                case ToolKind.WiFiAnalyzer: await Task.Run(RunWiFiAnalyzer, ct); break;
                case ToolKind.WakeOnLan: await RunWakeOnLanAsync(ct); break;
                case ToolKind.NtpCheck: await RunNtpCheckAsync(ct); break;
                case ToolKind.NatCheck: await RunNatCheckAsync(ct); break;
                case ToolKind.LanDiscovery: await RunLanDiscoveryAsync(s, ct); break;
                case ToolKind.InternetSpeedTest: await RunInternetSpeedTestAsync(s, ct); break;
                case ToolKind.SnmpPoll: await RunSnmpPollAsync(s, ct); break;
                case ToolKind.PacketCapture: await RunPacketCaptureAsync(ct); break;
                case ToolKind.Plugins: await RunPluginsAsync(ct); break;
                case ToolKind.Bufferbloat: await RunBufferbloatAsync(s, ct); break;
                case ToolKind.DnsApply: await Task.Run(RunDnsApply, ct); break;
                default: throw new InvalidOperationException(LocalizationService.Get("Str.Vm.Tools.UnknownTool", "Unknown tool."));
            }
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Finished", "{0} finished."), tool.Name);
            _notifier.SetStatus(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Finished", "{0} finished."), tool.Name));
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.StatusCancelled", "{0} cancelled."), tool.Name);
            Append(LocalizationService.Get("Str.Vm.Tools.CancelledLine", "[cancelled]"));
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.StatusFailed", "{0} failed: {1}"), tool.Name, ex.Message);
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.ErrorLine", "[error] {0}"), ex.Message));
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
            throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.RequireTarget", "{0} is required for this tool."), label ?? LocalizationService.Get("Str.Vm.Tools.LabelTarget", "A target")));
        return value;
    }

    private async Task RunPingAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var count = Math.Clamp(int.TryParse(DetailInput, out var c) ? c : 4, 1, 20);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Pinging", "Pinging {0} with {1} packet(s)…"), host, count));
        var result = await _ping.PingAsync(host, count, s.PingTimeoutMs, s.PingIntervalMs, ct);
        foreach (var packet in result.Packets)
            Append(packet.Success
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PingReply", "  #{0}: reply from {1} in {2:F1} ms"), packet.Sequence, packet.Address, packet.RoundTripMs)
                : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PingStatus", "  #{0}: {1}"), packet.Sequence, packet.Status));
        var st = result.Statistics;
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PingStats", "  Sent {0}, received {1}, loss {2:F0}%"), st.Sent, st.Received, st.PacketLossPercent));
        if (st.MinMs is not null)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PingMinAvgMax", "  min {0:F1} / avg {1:F1} / max {2:F1} ms, jitter {3:F1} ms"), st.MinMs, st.AverageMs, st.MaxMs, st.JitterMs));
    }

    private async Task RunTracerouteAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var hops = Math.Clamp(int.TryParse(DetailInput, out var h) ? h : s.TraceMaxHops, 1, 30);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Tracing", "Tracing route to {0}, max {1} hops…"), host, hops));
        var result = await _trace.TraceAsync(host, hops, s.PingTimeoutMs, ct);
        foreach (var hop in result.Hops)
            Append(hop.TimedOut
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HopTimeout", "  {0,2}: * * * (timeout)"), hop.Hop)
                : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HopLine", "  {0,2}: {1,-16} {2,-28} {3,7:F1} ms"), hop.Hop, hop.Address, hop.Hostname, hop.RttMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.TraceFamily", "  Family: {0}, {1} of {2} hops responded"), result.Family, result.Hops.Count(h => !h.TimedOut), result.Hops.Count));
        await BuildRouteMapAsync(result, s, ct);
    }

    /// <summary>Traceroute route-map points (v2.0.0); only geolocated hops appear.</summary>
    [ObservableProperty] private IReadOnlyList<RouteMapPoint> _routePoints = [];
    /// <summary>Whether the route map is shown under the traceroute output.</summary>
    [ObservableProperty] private bool _showRouteMap;

    private async Task BuildRouteMapAsync(TracerouteResult result, AppSettings s, CancellationToken ct)
    {
        try
        {
            using var geo = new GeoIpService(string.IsNullOrWhiteSpace(s.GeoIpEndpoint) ? null : s.GeoIpEndpoint);
            var located = await geo.GeolocateRouteAsync(
                result.Hops.Where(h => !h.TimedOut && h.Address is not null).Select(h => h.Address!), ct);
            var points = new List<RouteMapPoint>();
            foreach (var hop in result.Hops)
            {
                if (hop.TimedOut || hop.Address is null) continue;
                if (located.TryGetValue(hop.Address, out var info) && info is { Latitude: { } lat, Longitude: { } lon })
                    points.Add(new RouteMapPoint(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HopLabel", "Hop {0} · {1}"), hop.Hop, hop.Address), hop.Address, lat, lon, hop.RttMs));
            }
            RoutePoints = points;
            Append(points.Count > 0
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RouteMapLocated", "  Route map: {0} hop(s) geolocated — toggle 'Map' above the output to view."), points.Count)
                : LocalizationService.Get("Str.Vm.Tools.Out.RouteMapNone", "  Route map: no hop could be geolocated (private or unlocated addresses are skipped)."));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RouteMapUnavailable", "  Route map unavailable: {0}"), ex.Message)); }
    }

    private async Task RunLanDiscoveryAsync(AppSettings s, CancellationToken ct)
    {
        var discovery = s.Discovery ?? new DiscoverySettings();
        if (!string.IsNullOrWhiteSpace(DetailInput))
            discovery = new DiscoverySettings
            {
                AlertOnNewDevice = discovery.AlertOnNewDevice,
                SubnetOverride = DetailInput.Trim(),
                ScanTimeoutMs = discovery.ScanTimeoutMs
            };
        Append(string.IsNullOrWhiteSpace(discovery.SubnetOverride)
            ? LocalizationService.Get("Str.Vm.Tools.Out.ScanningPrimary", "Scanning the primary local subnet…")
            : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ScanningCidr", "Scanning {0}…"), discovery.SubnetOverride));
        var devices = await _discovery.ScanAsync(discovery, ct);
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NetworkDiagnosticSuiteProfessional");
        Directory.CreateDirectory(appData);
        var baselinePath = Path.Combine(appData, "device-baseline.json");
        var firstScan = !File.Exists(baselinePath);
        var baseline = new DeviceBaseline(baselinePath);
        var newDevices = firstScan ? [] : baseline.Diff(devices).NewDevices;
        var newKeys = new HashSet<string>(newDevices.Select(d => d.Mac ?? d.Ip), StringComparer.OrdinalIgnoreCase);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.DeviceHeader", "{0,-16} {1,-19} {2,-22} {3}"), LocalizationService.Get("Str.Vm.Tools.Out.ColIp", "IP"), LocalizationService.Get("Str.Vm.Tools.Out.ColMac", "MAC"), LocalizationService.Get("Str.Vm.Tools.Out.ColVendor", "Vendor"), LocalizationService.Get("Str.Vm.Tools.Out.ColHostname", "Hostname")));
        foreach (var d in devices)
        {
            var isNew = newKeys.Contains(d.Mac ?? d.Ip);
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.DeviceRow", "{0}{1,-16} {2,-19} {3,-22} {4}"), isNew ? LocalizationService.Get("Str.Vm.Tools.Out.NewTag", "[NEW] ") : "", d.Ip, d.Mac ?? "—", d.Vendor ?? "—", d.Hostname ?? "—"));
        }
        if (firstScan)
        {
            baseline.Save(devices);
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.BaselineEstablished", "Baseline established with {0} device(s) ({1}). Future scans flag new devices."), devices.Count, baselinePath));
        }
        else
        {
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.DevicesFound", "{0} device(s) found; {1} new since the baseline."), devices.Count, newDevices.Count));
            if (discovery.AlertOnNewDevice)
            {
                foreach (var d in newDevices)
                {
                    try
                    {
                        await _eventRecorder.RecordAsync(new NetworkEvent(DateTimeOffset.Now,
                            EventCategory.Connectivity, EventSeverity.Warning, d.Ip,
                            $"New device on the LAN: {d.Ip} ({d.Mac ?? "unknown MAC"}) {d.Hostname ?? ""}".Trim(),
                            "LAN discovery diff against the known-device baseline."));
                    }
                    catch (Exception) { /* recording must not fail the scan */ }
                }
            }
            baseline.Update(devices);
        }
    }

    private async Task RunInternetSpeedTestAsync(AppSettings s, CancellationToken ct)
    {
        Append(LocalizationService.Get("Str.Vm.Tools.Out.Measuring", "Measuring… (latency probes, then a real download and upload — this uses data)"));
        StatusText = LocalizationService.Get("Str.Vm.Tools.StatusSpeedRunning", "Speed test running…");
        var result = await _speedTest.MeasureAsync(s.SpeedTest ?? new SpeedTestSettings(), ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Latency", "  Latency:  {0:F0} ms"), result.LatencyMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Download", "  Download: {0:F1} Mbps"), result.DownloadMbps));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Upload", "  Upload:   {0:F1} Mbps"), result.UploadMbps));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Server", "  Server:   {0}"), result.ServerUrl));
        if (result.Error is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Warn", "  [warn] {0}"), result.Error));
        try
        {
            await _history.RecordSpeedTestAsync(result.TimestampUtc, result.DownloadMbps, result.UploadMbps,
                result.LatencyMs, result.ServerUrl, result.Error);
            Append(LocalizationService.Get("Str.Vm.Tools.Out.RecordedSqlite", "  Recorded in the SQLite history store."));
        }
        catch (Exception ex) { Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RecordFailed", "  [warn] Could not record to SQLite: {0}"), ex.Message)); }
        var history = _speedTest.History;
        if (history.Count > 1)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.RecentResults", "  Recent results (service history):"));
            foreach (var h in history.Take(5))
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RecentRow", "    {0:MM-dd HH:mm}  ↓ {1:F1}  ↑ {2:F1} Mbps  {3:F0} ms"), h.TimestampUtc.ToLocalTime(), h.DownloadMbps, h.UploadMbps, h.LatencyMs));
        }
    }

    private async Task RunBufferbloatAsync(AppSettings s, CancellationToken ct)
    {
        Append(LocalizationService.Get("Str.Vm.Tools.Out.MeasuringBufferbloat", "Measuring bufferbloat… (idle latency, then latency under download and upload load — this uses data)"));
        StatusText = LocalizationService.Get("Str.Vm.Tools.StatusBufferbloatRunning", "Bufferbloat test running…");
        using var service = new BufferbloatService();
        var result = await service.MeasureAsync(s.SpeedTest ?? new SpeedTestSettings(), ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.IdleLatency", "  Idle latency:            {0:F0} ms"), result.IdleLatencyMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.LoadedDownloadLatency", "  Latency under download:  {0:F0} ms"), result.LoadedDownloadLatencyMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.LoadedUploadLatency", "  Latency under upload:    {0:F0} ms"), result.LoadedUploadLatencyMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.BufferbloatGrade", "  Bufferbloat grade:       {0}"), result.Grade));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.BufferbloatServer", "  Server:                  {0} (the speed-test endpoint — results reflect the endpoint and path too)"), result.ServerUrl));
        if (result.Error is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Warn", "  [warn] {0}"), result.Error));
    }

    private void RunDnsApply()
    {
        var service = new SystemDnsService();
        var input = Target.Trim();
        SystemDnsChangeResult result;
        if (input.Equals("auto", StringComparison.OrdinalIgnoreCase)
            || input.Equals("dhcp", StringComparison.OrdinalIgnoreCase)
            || input.Equals("restore", StringComparison.OrdinalIgnoreCase))
        {
            result = service.RestoreAutomatic();
        }
        else if (KnownDnsResolvers.Find(input) is { } known)
        {
            var servers = new List<string> { known.Primary };
            if (known.Secondary is not null) servers.Add(known.Secondary);
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ApplyingDns", "Applying {0} DNS ({1})…"), known.Name, string.Join(", ", servers)));
            result = service.Apply(servers);
        }
        else
        {
            var servers = input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(ip => System.Net.IPAddress.TryParse(ip, out _)).ToList();
            if (servers.Count == 0)
            {
                Append(LocalizationService.Get("Str.Vm.Tools.Out.DnsCatalogError", "  [error] Enter a catalog name (Shecan, Electro, Radar, Cloudflare, Google, Quad9), comma-separated DNS IPs, or 'auto'."));
                return;
            }
            result = service.Apply(servers);
        }
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ResultLine", "  {0} {1}"), result.Success ? "[ok]" : "[error]", result.Message));
    }

    private async Task RunSnmpPollAsync(AppSettings s, CancellationToken ct)
    {
        var devices = s.SnmpDevices ?? [];
        if (devices.Count == 0)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.NoSnmpDevices", "No SNMP devices configured. Add devices in Settings → SNMP devices."));
            return;
        }
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PollingSnmp", "Polling {0} SNMP device(s)…"), devices.Count));
        var results = await _snmp.PollAllAsync(devices, ct);
        foreach (var r in results)
        {
            if (!r.Reachable)
            {
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SnmpUnreachable", "  {0} ({1}): UNREACHABLE — {2}"), r.Name, r.Host, r.Error ?? LocalizationService.Get("Str.Vm.Tools.Out.NoResponse", "no response")));
                continue;
            }
            var up = r.Interfaces.Count(i => string.Equals(i.OperStatus, "up", StringComparison.OrdinalIgnoreCase));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SnmpUp", "  {0} ({1}): UP — sysName {2}, uptime {3}, interfaces {4} ({5} up / {6} down)"), r.Name, r.Host, r.SysName ?? "—", r.Uptime?.ToString() ?? "—", r.Interfaces.Count, up, r.Interfaces.Count - up));
            if (r.Error is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.WarnIndent", "    [warn] {0}"), r.Error));
        }
    }

    private async Task RunPacketCaptureAsync(CancellationToken ct)
    {
        var iface = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelInterfaceIp", "An interface IP"));
        var parts = (DetailInput ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var seconds = parts.Length > 0 && int.TryParse(parts[0], out var sec) ? PacketCaptureService.ClampSeconds(sec) : 10;
        var packets = parts.Length > 1 && int.TryParse(parts[1], out var pk) ? PacketCaptureService.ClampPackets(pk) : 1000;
        var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
        var dir = OutputPaths.EnsureSection(run, ExportSection.Network);
        var outPath = Path.Combine(dir, $"capture_{DateTime.Now:yyyyMMdd_HHmmss}.pcap");
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Capturing", "Capturing on {0} for up to {1} s / {2} packet(s) → {3}"), iface, seconds, packets, outPath));
        var result = await PacketCaptureService.CaptureAsync(iface, seconds, packets, outPath, ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Backend", "  Backend: {0}"), result.BackendUsed));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PacketsWritten", "  Packets written: {0} ({1} bytes)"), result.PacketsWritten, result.BytesWritten));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.FileLine", "  File: {0}"), result.FilePath));
        if (result.Error is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Warn", "  [warn] {0}"), result.Error));
    }

    private async Task RunPluginsAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        var catalog = new PluginCatalog(settings.Plugins ?? new PluginSettings());
        var descriptors = catalog.Discover();
        var wanted = (DetailInput ?? "").Trim();
        if (string.IsNullOrWhiteSpace(wanted))
        {
            if (descriptors.Count == 0)
            {
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.NoPlugins", "No plugins found. Folder: {0} (plugins master switch: {1})"), PluginCatalog.ResolveFolder(settings.Plugins?.Folder), settings.Plugins?.Enabled == true ? LocalizationService.Get("Str.Vm.Tools.Out.On", "on") : LocalizationService.Get("Str.Vm.Tools.Out.Off", "off")));
                return;
            }
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PluginsHeader", "{0,-24} {1,-8} {2,-6} {3}"), LocalizationService.Get("Str.Vm.Tools.Out.ColId", "Id"), LocalizationService.Get("Str.Vm.Tools.Out.ColEnabled", "Enabled"), LocalizationService.Get("Str.Vm.Tools.Out.ColValid", "Valid"), LocalizationService.Get("Str.Vm.Tools.Out.ColNameDescription", "Name / description")));
            foreach (var d in descriptors)
            {
                if (d.Manifest is { } m)
                    Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PluginRow", "{0,-24} {1,-8} {2,-6} {3} — {4}"), m.Id, m.Enabled ? LocalizationService.Get("Str.Vm.Tools.Out.Yes", "yes") : LocalizationService.Get("Str.Vm.Tools.Out.No", "no"), d.IsValid ? LocalizationService.Get("Str.Vm.Tools.Out.Yes", "yes") : LocalizationService.Get("Str.Vm.Tools.Out.No", "no"), m.Name, m.Description));
                else
                    Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PluginInvalidRow", "{0,-24} {1,-8} {2,-6} {3}"), d.DisplayName, "—", LocalizationService.Get("Str.Vm.Tools.Out.No", "no"), string.Join(" ", d.Errors)));
            }
            Append(LocalizationService.Get("Str.Vm.Tools.Out.EnterPluginId", "Enter a plugin id in the detail field and Run again to execute it."));
            return;
        }
        var descriptor = descriptors.FirstOrDefault(d =>
            string.Equals(d.Manifest?.Id, wanted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(d.DisplayName, wanted, StringComparison.OrdinalIgnoreCase));
        if (descriptor is null)
        {
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PluginNotFound", "[error] No plugin with id '{0}' was discovered."), wanted));
            return;
        }
        var runner = new PluginRunner(settings);
        var result = await runner.RunAsync(descriptor, string.IsNullOrWhiteSpace(Target) ? null : Target.Trim(), ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PluginFinished", "Plugin '{0}' finished in {1} ms (exit {2})."), descriptor.DisplayName, result.DurationMs, result.ExitCode?.ToString(CultureInfo.CurrentCulture) ?? "—"));
        foreach (var line in result.ToDisplayLines()) Append(line);
    }

    private async Task RunMtrAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var cycles = Math.Clamp(int.TryParse(DetailInput, out var c) ? c : 20, 1, 200);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrStart", "MTR to {0}: up to {1} cycles, max {2} hops — Cancel stops early…"), host, cycles, s.TraceMaxHops));
        var mtr = new ContinuousTracerouteService(_trace);
        mtr.CycleCompleted += (_, e) =>
        {
            if (e.Cycle % 5 == 0) PrintMtrTable(e.Hops, e.Cycle);
            else Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrCycle", "  cycle {0}/{1}…"), e.Cycle, cycles));
        };
        mtr.Faulted += (_, ex) => Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrCycleFailed", "  [warn] trace cycle failed ({0}) — continuing"), ex.GetType().Name));
        try
        {
            var done = await mtr.RunAsync(host, s.TraceMaxHops, s.PingTimeoutMs, 0, cycles, ct);
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrFinished", "MTR finished: {0} cycle(s) completed."), done));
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
        Append(cycle is { } n ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrStatsAfterCycle", "  --- hop statistics after cycle {0} ---"), n) : LocalizationService.Get("Str.Vm.Tools.Out.MtrStatsPartial", "  --- hop statistics (partial run) ---"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrHeader", "  {0,3}  {1,-28} {2,6} {3,5} {4,8} {5,8} {6,8} {7,8}"), LocalizationService.Get("Str.Vm.Tools.Out.ColHop", "Hop"), LocalizationService.Get("Str.Vm.Tools.Out.ColHost", "Host"), LocalizationService.Get("Str.Vm.Tools.Out.ColLoss", "Loss%"), LocalizationService.Get("Str.Vm.Tools.Out.ColSent", "Sent"), LocalizationService.Get("Str.Vm.Tools.Out.ColLast", "Last"), LocalizationService.Get("Str.Vm.Tools.Out.ColAvg", "Avg"), LocalizationService.Get("Str.Vm.Tools.Out.ColBest", "Best"), LocalizationService.Get("Str.Vm.Tools.Out.ColWorst", "Worst")));
        foreach (var h in hops)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MtrRow", "  {0,3}  {1,-28} {2,5:F1}% {3,5} {4} {5} {6} {7}"), h.Hop, (h.Address ?? "*") + (h.Hostname is null ? "" : $" ({h.Hostname})"), h.LossPercent, h.Sent, Ms(h.LastMs), Ms(h.AverageMs), Ms(h.MinMs), Ms(h.MaxMs)));
        static string Ms(double? v) => v is { } x ? $"{x,8:F1}" : $"{"--",8}";
    }

    private async Task RunDnsLookupAsync(AppSettings s, CancellationToken ct)
    {
        var name = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelDomainName", "A domain name"));
        var type = (DetailInput ?? "A").Trim().ToUpperInvariant();
        if (type.Contains(' ')) type = type.Split(' ')[0];
        var resolver = s.DnsResolvers.FirstOrDefault(r => !r.Equals("System", StringComparison.OrdinalIgnoreCase));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Resolving", "Resolving {0} ({1}) via {2} (cached by the DNS cache)…"), name, type, resolver ?? LocalizationService.Get("Str.Vm.Tools.Out.SystemWord", "system")));
        var answer = await _dnsCache.QueryAsync(_dns, name, type, resolver, s.DnsTimeoutMs, ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ResolverLine", "  Resolver: {0} · {1} · {2:F0} ms (cache hits {3}/{4})"), answer.Resolver, answer.Success ? LocalizationService.Get("Str.Vm.Tools.Out.SuccessWord", "SUCCESS") : LocalizationService.Get("Str.Vm.Tools.Out.FailedWord", "FAILED"), answer.ElapsedMs, _dnsCache.Hits, _dnsCache.Hits + _dnsCache.Misses));
        foreach (var a in answer.Answers) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValueLine", "  {0}"), a));
        if (answer.Error is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ErrorPrefix", "  Error: {0}"), answer.Error));
    }

    private async Task RunReverseDnsAsync(CancellationToken ct)
    {
        var host = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelIpAddress", "An IP address"));
        if (!IPAddress.TryParse(host, out var ip)) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.InvalidIp", "'{0}' is not a valid IP address."), host));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ReverseLookup", "Reverse lookup for {0}…"), ip));
        var name = await _dns.ReverseLookupAsync(ip, ct);
        Append(name is null ? LocalizationService.Get("Str.Vm.Tools.Out.NoPtr", "  No PTR record found for this address.") : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValueLine", "  {0}"), name));
    }

    private async Task RunPortsAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget();
        var ports = ParsePortList(DetailInput, out var error);
        if (ports.Count == 0) throw new InvalidOperationException(error ?? LocalizationService.Get("Str.Vm.Tools.EnterPortsExample", "Enter at least one port, e.g. 443, 8080-8082."));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.CheckingPorts", "Checking {0} port(s) on {1}…"), ports.Count, host));
        var results = await _ports.ScanAsync(host, ports, Math.Max(s.PingTimeoutMs, 1000), 16, ct);
        foreach (var r in results)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PortRow", "  {0,-6} {1,-8} {2,-18} {3,7:F0} ms"), r.Port, r.State, r.Service, r.ElapsedMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PortSummary", "  {0} open / {1} checked"), results.Count(p => p.State == PortState.Open), results.Count));
    }

    private static List<int> ParsePortList(string? input, out string? error)
    {
        error = null;
        var ports = new SortedSet<int>();
        if (string.IsNullOrWhiteSpace(input)) { error = LocalizationService.Get("Str.Vm.Tools.EnterAtLeastOnePort", "Enter at least one port."); return []; }
        foreach (var part in input.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-');
            if (range.Length == 2 && int.TryParse(range[0], out var lo) && int.TryParse(range[1], out var hi))
            {
                if (lo is < 1 or > 65535 || hi is < 1 or > 65535 || lo > hi) { error = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.InvalidPortRange", "'{0}' is not a valid port range."), part); return []; }
                for (var p = lo; p <= hi && ports.Count < 256; p++) ports.Add(p);
            }
            else if (int.TryParse(part, out var single))
            {
                if (single is < 1 or > 65535) { error = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.InvalidPortValue", "'{0}' is not a valid port."), single); return []; }
                ports.Add(single);
            }
            else { error = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.InvalidPortOrRange", "'{0}' is not a valid port or range."), part); return []; }
        }
        return [.. ports];
    }

    private async Task RunIpScannerAsync(AppSettings s, CancellationToken ct)
    {
        Append(LocalizationService.Get("Str.Vm.Tools.Out.ScanningSubnet", "Scanning the local /24 subnet (bounded, safe concurrency)…"));
        var hosts = await _lan.DiscoverAsync(Math.Min(s.PingTimeoutMs, 800), 32, ct);
        var responded = hosts.Where(h => h.Responded).ToList();
        foreach (var host in responded)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ScanHostRow", "  {0,-16} {1,-24} {2,-18} {3} ms"), host.Address, host.Hostname ?? "-", host.MacAddress ?? "-", host.LatencyMs?.ToString("F0", CultureInfo.CurrentCulture) ?? "-"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RespondedSummary", "  {0} device(s) responded of {1} candidate(s)"), responded.Count, hosts.Count));
        var gateway = _inventory.GetDefaultGateway();
        if (gateway is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.DefaultGateway", "  Default gateway: {0}"), gateway));
    }

    private void RunSubnetCalculator()
    {
        var input = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelCidr", "An address in CIDR form"));
        if (!SubnetCalculator.TryParse(input, out var info, out var error))
            throw new InvalidOperationException(error);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetAddress", "  Address        : {0}/{1}"), info!.IpAddress, info.PrefixLength));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetNetwork", "  Network        : {0}"), info.NetworkAddress));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetBroadcast", "  Broadcast      : {0}"), info.BroadcastAddress));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetUsableHosts", "  Usable hosts   : {0} – {1}  ({2:N0} hosts)"), info.FirstUsableHost, info.LastUsableHost, info.UsableHosts));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetMask", "  Subnet mask    : {0}  (wildcard {1})"), info.SubnetMask, info.WildcardMask));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetTotal", "  Total addresses: {0:N0}"), info.TotalAddresses));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetClassScope", "  Class / scope  : {0} · {1}"), info.AddressClass, info.Scope));

        if (!string.IsNullOrWhiteSpace(DetailInput) && int.TryParse(DetailInput.Trim(), out var split))
        {
            if (!SubnetCalculator.TrySplit(input, split, out var subnets, out var splitError))
                throw new InvalidOperationException(splitError);
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetSplitInto", "  Split into /{0} — {1} subnet(s):"), split, subnets.Count));
            foreach (var sub in subnets.Take(64))
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetSplitRow", "    {0}/{1}  hosts {2} – {3}"), sub.NetworkAddress, sub.PrefixLength, sub.FirstUsableHost, sub.LastUsableHost));
            if (subnets.Count > 64) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubnetSplitMore", "    … and {0} more"), subnets.Count - 64));
        }
    }

    private async Task RunWhoisAsync(CancellationToken ct)
    {
        var domain = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelDomainName", "A domain name"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.WhoisLookup", "WHOIS lookup for {0} (IANA → registrar referral)…"), domain));
        var result = await WhoisService.QueryAsync(domain, 8000, ct);
        if (!string.IsNullOrEmpty(result.Server)) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ServerLine", "  Server: {0}"), result.Server));
        if (result.Registrar is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RegistrarLine", "  Registrar: {0}"), result.Registrar));
        if (result.CreationDate is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.CreatedLine", "  Created: {0}"), result.CreationDate));
        if (result.ExpirationDate is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ExpiresLine", "  Expires: {0}"), result.ExpirationDate));
        if (result.NameServers.Count > 0)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.NameServersHeader", "  Name servers:"));
            foreach (var ns in result.NameServers) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValueIndent4", "    {0}"), ns));
        }
        if (result.Error is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValueLine", "  {0}"), result.Error));
        var trimmed = result.RawText.Length > 4000 ? result.RawText[..4000] + LocalizationService.Get("Str.Vm.Tools.Out.TruncatedSuffix", "\n  … (truncated)") : result.RawText;
        Append(LocalizationService.Get("Str.Vm.Tools.Out.WhoisRawHeader", "--- raw WHOIS response ---"));
        foreach (var line in trimmed.Split('\n')) Append("  " + line.TrimEnd());
    }

    private void RunArpTable()
    {
        var inventory = _inventory.CollectLocal(includeWifi: false);
        Append(LocalizationService.Get("Str.Vm.Tools.Out.ArpHeader", "ARP cache (IP ↔ MAC):"));
        if (inventory.Neighbors.Count == 0) { Append(LocalizationService.Get("Str.Vm.Tools.Out.ArpEmpty", "  (empty — ping some hosts first)")); return; }
        foreach (var n in inventory.Neighbors)
        {
            var vendor = n.MacAddress is null ? "" : " · " + (MacVendorService.Lookup(n.MacAddress).Vendor ?? LocalizationService.Get("Str.Vm.Tools.Out.UnknownVendor", "unknown vendor"));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ArpRow", "  {0,-16} {1,-18} {2,-10}{3}"), n.Address, n.MacAddress ?? "-", n.State ?? "-", vendor));
        }
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ArpEntries", "  {0} entr(ies)"), inventory.Neighbors.Count));
    }

    private void RunRouteTable()
    {
        var inventory = _inventory.CollectLocal(includeWifi: false);
        Append(LocalizationService.Get("Str.Vm.Tools.Out.RouteHeader", "IPv4 routing table (destination / mask → gateway, metric):"));
        foreach (var r in inventory.Routes)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RouteRow", "  {0,-16} {1,-16} via {2,-16} if {3,-12} metric {4}"), r.Destination, r.Mask, r.Gateway, r.Interface, r.Metric?.ToString(CultureInfo.CurrentCulture) ?? "-"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RoutesCount", "  {0} route(s)"), inventory.Routes.Count));
    }

    private void RunInterfaces()
    {
        var inventory = _inventory.CollectLocal(includeWifi: true);
        Append(LocalizationService.Get("Str.Vm.Tools.Out.AdaptersHeader", "Network adapters:"));
        foreach (var a in inventory.Adapters)
        {
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.AdapterLine", "  [{0}] {1} — {2} ({3})"), a.Status, a.Name, a.Type, a.Description));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MacMtuLine", "     MAC: {0} · MTU: {1}"), a.MacAddress ?? "-", a.Mtu?.ToString(CultureInfo.CurrentCulture) ?? "-"));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Ipv4Line", "     IPv4: {0}"), string.Join(", ", a.IPv4.Count > 0 ? a.IPv4 : ["-"])));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Ipv6Line", "     IPv6: {0}"), string.Join(", ", a.IPv6.Count > 0 ? a.IPv6 : ["-"])));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.GatewayDnsLine", "     Gateway: {0} · DNS: {1}"), string.Join(", ", a.Gateways.Count > 0 ? a.Gateways : ["-"]), string.Join(", ", a.DnsServers.Take(3))));
            if (a.BytesReceived is not null)
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.TrafficLine", "     Traffic: ↓ {0:F1} MB · ↑ {1:F1} MB"), a.BytesReceived / 1024.0 / 1024.0, a.BytesSent / 1024.0 / 1024.0));
        }
        if (inventory.WiFi is { State: not null } wifi && wifi.State != "Not Available")
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.WifiLine", "  Wi-Fi: SSID {0} · signal {1} · channel {2} · {3}"), wifi.Ssid ?? "-", wifi.Signal ?? "-", wifi.Channel ?? "-", wifi.LinkSpeed ?? "-"));
    }

    private async Task RunPublicIpAsync(CancellationToken ct)
    {
        string? specific = null;
        var detailInput = DetailInput?.Trim();
        if (!string.IsNullOrWhiteSpace(detailInput)) specific = detailInput;
        string publicIp;
        if (specific is not null)
        {
            publicIp = specific;
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.LookingUpProvided", "Looking up the provided address {0}…"), specific));
        }
        else
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.DetectingPublicIp", "Detecting the public IP address…"));
            var publicIpResult = await _inventory.GetPublicIpAsync(ct);
            var (ip, error) = (publicIpResult.PublicIp, publicIpResult.Error);
            if (ip is null) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.CouldNotDetectPublicIp", "Could not detect the public IP: {0}"), error));
            publicIp = ip;
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.PublicIpLine", "  Public IP: {0}"), ip));
        }
        var geo = await _geoIp.QueryAsync(publicIp, ct);
        if (geo.Error is not null) { Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.GeolocationError", "  Geolocation: {0}"), geo.Error)); return; }
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.CountryLine", "  Country    : {0} ({1})"), geo.Country, geo.CountryCode));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RegionCityLine", "  Region/City: {0} / {1}"), geo.Region, geo.City));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.TimezoneLine", "  Timezone   : {0}"), geo.Timezone));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.IspLine", "  ISP        : {0}"), geo.Isp));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.OrgLine", "  Org/AS     : {0} · {1}"), geo.Organization, geo.AsNumber));
        if (geo.Latitude is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.CoordinatesLine", "  Coordinates: {0:F3}, {1:F3}"), geo.Latitude, geo.Longitude));
    }

    private void RunMacLookup()
    {
        var mac = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelMac", "A MAC address"));
        var info = MacVendorService.Lookup(mac);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MacLine", "  MAC    : {0}"), info.MacAddress));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.OuiLine", "  OUI    : {0}"), info.Oui));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.VendorLine", "  Vendor : {0}"), info.Vendor ?? LocalizationService.Get("Str.Vm.Tools.Out.UnknownOffline", "unknown (offline table)")));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SourceLine", "  Source : {0}"), info.Source));
    }

    private async Task RunHttpHeadersAsync(AppSettings s, CancellationToken ct)
    {
        var url = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelUrl", "A URL"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.Probing", "Probing {0}…"), url));
        var probe = await _http.ProbeAsync(url, s.HttpTimeoutMs, ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HttpStatusLine", "  Status: {0}{1} {2}"), probe.Success ? LocalizationService.Get("Str.Vm.Tools.Out.OkWord", "OK ") : LocalizationService.Get("Str.Vm.Tools.Out.FailWord", "FAIL "), probe.StatusCode?.ToString(CultureInfo.CurrentCulture) ?? "-", probe.ReasonPhrase ?? ""));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HttpTimingLine", "  Timing: DNS {0:F0} ms · TCP {1:F0} ms · TLS {2:F0} ms · total {3:F0} ms"), probe.DnsMs, probe.TcpMs, probe.TlsMs, probe.TotalMs));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HttpBodyLine", "  Body received: {0:F1} KB"), probe.ResponseBytes / 1024.0));
        Append(LocalizationService.Get("Str.Vm.Tools.Out.HeadersHeader", "  Response headers:"));
        foreach (var (key, value) in probe.Headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.HeaderRow", "    {0}: {1}"), key, value.Length > 160 ? value[..160] + "…" : value));
    }

    private async Task RunSslAsync(AppSettings s, CancellationToken ct)
    {
        var host = RequireTarget(LocalizationService.Get("Str.Vm.Tools.LabelHostName", "A host name"));
        var port = string.IsNullOrWhiteSpace(DetailInput) ? 443 : Math.Clamp(int.TryParse(DetailInput, out var p) ? p : 443, 1, 65535);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.InspectingCert", "Inspecting the TLS certificate of {0}:{1}…"), host, port));
        var cert = await _http.CheckCertificateAsync(host, port, Math.Max(s.HttpTimeoutMs, 4000), ct);
        if (cert.Error is not null && !cert.Success) { Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ErrorPrefix", "  Error: {0}"), cert.Error)); return; }
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.TlsVersionLine", "  TLS version : {0}"), cert.TlsVersion ?? "-"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SubjectLine", "  Subject     : {0}"), cert.Subject ?? "-"));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.IssuerLine", "  Issuer      : {0}"), cert.Issuer ?? "-"));
        if (cert.NotBefore is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValidFromLine", "  Valid from  : {0:yyyy-MM-dd}"), cert.NotBefore));
        if (cert.NotAfter is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValidUntilLine", "  Valid until : {0:yyyy-MM-dd} ({1} day(s) remaining)"), cert.NotAfter, cert.DaysRemaining));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.CertStatusLine", "  Status      : {0}"), cert.DaysRemaining is > 0 ? LocalizationService.Get("Str.Vm.Tools.Out.ValidWord", "VALID") : LocalizationService.Get("Str.Vm.Tools.Out.ExpiredWord", "EXPIRED / INVALID")));
        if (cert.ChainSubjects.Count > 0)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.ChainHeader", "  Chain:"));
            foreach (var subject in cert.ChainSubjects) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ValueIndent4", "    {0}"), subject));
        }
    }

    private async Task RunSpeedTestAsync(AppSettings s, CancellationToken ct)
    {
        var mb = Math.Clamp(int.TryParse(DetailInput, out var m) ? m : s.BandwidthMb, 1, 100);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RunningSpeedTest", "Running a {0} MB per-direction speed test against speed.cloudflare.com…"), mb));
        var result = await _bandwidth.RunAsync(mb, ct);
        if (result.Error is not null && result.DownloadMbps is null && result.UploadMbps is null)
            throw new InvalidOperationException(result.Error);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SpeedDownloadLine", "  Download: {0} Mbps ({1:F1} MB in {2:F1} s)"), result.DownloadMbps?.ToString("F1", CultureInfo.CurrentCulture) ?? "-", result.DownloadBytes / 1024.0 / 1024.0, result.DownloadSeconds));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SpeedUploadLine", "  Upload  : {0} Mbps ({1:F1} MB in {2:F1} s)"), result.UploadMbps?.ToString("F1", CultureInfo.CurrentCulture) ?? "-", result.UploadBytes / 1024.0 / 1024.0, result.UploadSeconds));
        if (result.StabilityPercent is not null) Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.StabilityLine", "  Stability: {0:F0}%"), result.StabilityPercent));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.EndpointLine", "  Endpoint: {0}"), result.Endpoint));
    }

    private void RunWiFiAnalyzer()
    {
        var inventory = _inventory.CollectLocal(includeWifi: true);
        if (inventory.WiFi is { } current && current.State == "connected" && current.Ssid is not null)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.CurrentConnectionHeader", "Current connection:"));
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.CurrentConnectionLine", "  SSID {0} · BSSID {1} · channel {2} · signal {3} · {4}"), current.Ssid, current.Bssid ?? "-", current.Channel ?? "-", current.Signal ?? "-", current.LinkSpeed ?? "-"));
        }
        Append(LocalizationService.Get("Str.Vm.Tools.Out.NearbyHeader", "Nearby access points (strongest first):"));
        var networks = WiFiSurveyService.Survey().OrderByDescending(n => n.SignalPercent ?? 0).ToList();
        if (networks.Count == 0) { Append(LocalizationService.Get("Str.Vm.Tools.Out.NoNetworks", "  No wireless networks found (no adapter or not on Windows).")); return; }
        foreach (var n in networks)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.NetworkRow", "  {0,-26} {1,-18} ch {2,3} {3,-7} {4,3}%  {5}"), n.Ssid, n.Bssid, n.Channel?.ToString(CultureInfo.CurrentCulture) ?? "-", n.Band, n.SignalPercent?.ToString(CultureInfo.CurrentCulture), n.Authentication ?? ""));
        var channelGroups = networks.Where(n => n.Channel is not null).GroupBy(n => n.Channel)
            .Where(g => g.Count() > 1).OrderByDescending(g => g.Count()).ToList();
        if (channelGroups.Count > 0)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.OverlapHeader", "Channel overlap (potential interference):"));
            foreach (var group in channelGroups.Take(6))
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.OverlapRow", "  Channel {0}: {1} network(s) share this channel"), group.Key, group.Count()));
        }
        else Append(LocalizationService.Get("Str.Vm.Tools.Out.NoOverlap", "No channel overlap detected among the visible networks."));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.NetworksVisible", "  {0} network(s) visible"), networks.Count));
        var advice = WiFiChannelAdvisor.Advise(networks);
        if (advice.Count > 0)
        {
            Append(LocalizationService.Get("Str.Vm.Tools.Out.RecommendedHeader", "Recommended channels (least congested):"));
            foreach (var a in advice)
                Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RecommendedRow", "  {0}: channel {1} — {2}"), a.Band, a.Channel, a.Reason));
        }
    }

    private async Task RunWakeOnLanAsync(CancellationToken ct)
    {
        var broadcast = string.IsNullOrWhiteSpace(DetailInput) ? "255.255.255.255" : DetailInput.Trim();
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.SendingMagic", "Sending magic packet to {0} via {1}:9 …"), Target.Trim(), broadcast));
        var sentTo = await WakeOnLanService.SendAsync(Target.Trim(), broadcast, 9, ct);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.MagicSent", "Magic packet sent to {0}. If the device supports Wake-on-LAN and it is enabled in its firmware/OS, it should power on within a few seconds."), sentTo));
    }

    private async Task RunNtpCheckAsync(CancellationToken ct)
    {
        var server = string.IsNullOrWhiteSpace(Target) ? "pool.ntp.org" : Target.Trim();
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.QueryingNtp", "Querying {0} (UDP/123) …"), server));
        var result = await NtpService.CheckAsync(server, 3000, ct);
        var direction = result.OffsetMs >= 0 ? LocalizationService.Get("Str.Vm.Tools.Out.AheadOf", "ahead of") : LocalizationService.Get("Str.Vm.Tools.Out.Behind", "behind");
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ServerTimeLine", "Server time: {0:yyyy-MM-dd HH:mm:ss.fff}"), result.ServerTime.ToLocalTime()));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.ClockOffsetLine", "Clock offset: {0:F1} ms (this PC is {1} the server by {2:F1} ms)"), result.OffsetMs, direction, Math.Abs(result.OffsetMs)));
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.RoundTripLine", "Round trip: {0:F1} ms"), result.RoundTripMs));
        Append(Math.Abs(result.OffsetMs) <= 1000
            ? LocalizationService.Get("Str.Vm.Tools.Out.NtpVerdictGood", "Verdict: the clock is in good agreement with the time server.")
            : LocalizationService.Get("Str.Vm.Tools.Out.NtpVerdictBad", "Verdict: the clock differs noticeably — check the Windows time service and timezone."));
    }

    private async Task RunNatCheckAsync(CancellationToken ct)
    {
        var target = string.IsNullOrWhiteSpace(Target) ? "1.1.1.1" : Target.Trim();
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.TracingFirstHops", "Tracing the first hops towards {0} …"), target));
        var trace = await _trace.TraceAsync(target, 5, 2000, ct);
        foreach (var hop in trace.Hops)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.NatHopLine", "  Hop {0}: {1}{2}"), hop.Hop, hop.Address ?? LocalizationService.Get("Str.Vm.Tools.Out.NoReply", "(no reply)"), hop.TimedOut ? LocalizationService.Get("Str.Vm.Tools.Out.TimedOutSuffix", " — timed out") : ""));
        var (publicIp, _) = await _inventory.GetPublicIpAsync(ct);
        var analysis = NatAnalyzer.Classify(trace.Hops.Select(h => h.Address).ToList(), publicIp);
        Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.VerdictLine", "Verdict: {0}"), analysis.Kind));
        Append(analysis.Summary);
        foreach (var line in analysis.Evidence)
            Append(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Out.EvidenceLine", "  · {0}"), line));
    }

    /// <summary>Saves the tool output as TXT/JSON into Exports/Test_…/Network/.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Output.Count == 0)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Tools.ExportFirst", "Run a tool first, then export its output."), "Warning");
            return;
        }
        try
        {
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var section = OutputPaths.EnsureSection(run, ExportSection.Network);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.CurrentCulture);
            var name = $"{SelectedTool.Kind}_{stamp}";
            var txtFile = Path.Combine(section, name + ".txt");
            await File.WriteAllTextAsync(txtFile, string.Join(Environment.NewLine, Output), Encoding.UTF8);
            var jsonFile = Path.Combine(section, name + ".json");
            await File.WriteAllTextAsync(jsonFile, JsonSerializer.Serialize(new
            {
                tool = SelectedTool.Name, generatedAt = DateTime.Now, target = Target,
                detail = DetailInput, resultHeader = ResultHeader, lines = Output
            }, IndentedJsonOptions));
            OutputPaths.WriteRunManifest(run, $"Tools output: {SelectedTool.Name} (Network section)", AppVersion.Value);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Tools.Exported", "Tool output exported: {0}"), OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)), "Good");
            OutputPaths.Reveal(run);
        }
        catch (Exception ex)
        {
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.ExportFailed", "Export failed: {0}"), ex.Message), "Critical");
        }
    }
}
