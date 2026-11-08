using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>
/// Tools page: advanced DNS lookup (all record types), IPv4 subnet calculator,
/// Wi-Fi channel/signal analyzer and IP geolocation lookup.
/// </summary>
public partial class ToolsViewModel : ObservableObject
{
    private readonly IDnsService _dns;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly WiFiAnalyzerService _wifi = new();
    private readonly GeoIpService _geoIp = new();

    public ToolsViewModel(IDnsService dns, ISettingsService settings, IUiNotifier notifier)
    {
        _dns = dns; _settings = settings; _notifier = notifier;
        DnsResolvers = ["System DNS", .. _settings.Current.DnsResolvers.Where(r => !string.IsNullOrWhiteSpace(r))];
    }

    // ---- DNS lookup ----
    [ObservableProperty] private string _dnsQueryName = "cloudflare.com";
    [ObservableProperty] private string _selectedRecordType = "A";
    [ObservableProperty] private string _selectedResolver = "System DNS";
    [ObservableProperty] private bool _dnsBusy;
    [ObservableProperty] private string _dnsStatusText = "Pick a record type and run the lookup. MX/TXT/NS/CNAME/PTR use the selected resolver over UDP/53.";

    public ObservableCollection<string> RecordTypes { get; } = ["A", "AAAA", "CNAME", "MX", "TXT", "NS", "PTR"];
    public ObservableCollection<string> DnsResolvers { get; }
    public ObservableCollection<DnsAnswerRow> DnsResults { get; } = [];

    [RelayCommand]
    private async Task DnsLookupAsync()
    {
        if (DnsBusy) return;
        var name = DnsQueryName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _notifier.ShowToast("Enter a domain name to look up.", "Warning");
            return;
        }
        if (SelectedRecordType == "PTR" && !IPAddress.TryParse(name, out _))
        {
            _notifier.ShowToast("PTR lookups need an IP address (reverse DNS), e.g. 1.1.1.1.", "Warning");
            return;
        }
        DnsBusy = true;
        DnsStatusText = "Querying…";
        try
        {
            var resolver = SelectedResolver.StartsWith("System", StringComparison.OrdinalIgnoreCase) ? null : SelectedResolver;
            var answer = await _dns.QueryAsync(name, SelectedRecordType, resolver, _settings.Current.DnsTimeoutMs);
            DnsResults.Clear();
            foreach (var value in answer.Answers)
                DnsResults.Add(new DnsAnswerRow(value, answer.RecordType));
            DnsStatusText = answer.Success
                ? $"{answer.Answers.Count} record(s) in {answer.ElapsedMs:F1} ms via {answer.Resolver}."
                : $"Lookup failed: {answer.Error}";
            _notifier.SetStatus($"DNS {SelectedRecordType} {name}: {(answer.Success ? "OK" : "failed")}.");
        }
        catch (Exception ex)
        {
            DnsStatusText = "Lookup failed: " + ex.Message;
        }
        finally { DnsBusy = false; }
    }

    // ---- Subnet calculator ----
    [ObservableProperty] private string _subnetInput = "192.168.1.10/24";
    [ObservableProperty] private string _newPrefix = "26";
    [ObservableProperty] private ObservableCollection<string> _subnetResults = [];
    [ObservableProperty] private ObservableCollection<string> _subnetSplitResults = [];

    [RelayCommand]
    private void CalculateSubnet()
    {
        var info = SubnetCalculator.Calculate(SubnetInput);
        SubnetResults.Clear();
        if (!info.Valid)
        {
            SubnetResults.Add("Invalid input: " + info.Error);
            return;
        }
        SubnetResults.Add($"Network:      {info.Network} /{info.PrefixLength}");
        SubnetResults.Add($"Netmask:      {info.Netmask}   (wildcard {info.Wildcard})");
        SubnetResults.Add($"Broadcast:    {info.Broadcast}");
        SubnetResults.Add($"Host range:   {info.FirstHost} — {info.LastHost}");
        SubnetResults.Add($"Addresses:    {info.UsableHosts:N0} usable ({info.TotalAddresses:N0} total)");
        SubnetResults.Add($"Class/scope:  {info.AddressClass} · {info.Scope}");
        SubnetResults.Add($"Mask binary:  {info.BinaryMask}");
    }

    [RelayCommand]
    private void SplitSubnet()
    {
        if (!int.TryParse(NewPrefix, out var prefix))
        {
            SubnetSplitResults.Clear();
            SubnetSplitResults.Add("New prefix must be a number (0-32).");
            return;
        }
        SubnetSplitResults.Clear();
        foreach (var line in SubnetCalculator.SplitRange(SubnetInput, prefix))
            SubnetSplitResults.Add(line);
    }

    // ---- Wi-Fi analyzer ----
    [ObservableProperty] private bool _wifiBusy;
    [ObservableProperty] private string _wifiStatusText = "Scan for visible networks, channels, signal quality and congestion.";
    [ObservableProperty] private string _connectedNetwork = "";

    public ObservableCollection<WiFiNetworkRow> WifiNetworks { get; } = [];
    public ObservableCollection<ChannelLoad> ChannelLoads { get; } = [];

    [RelayCommand]
    private async Task ScanWifiAsync()
    {
        if (WifiBusy) return;
        WifiBusy = true;
        WifiStatusText = "Scanning…";
        try
        {
            var result = await Task.Run(() => _wifi.Analyze());
            WifiNetworks.Clear();
            ChannelLoads.Clear();
            if (!result.Success)
            {
                WifiStatusText = "Wi-Fi scan failed: " + result.Error;
                return;
            }
            ConnectedNetwork = string.IsNullOrWhiteSpace(result.ConnectedSsid) ? "Not connected" : $"Connected: {result.ConnectedSsid}";
            foreach (var n in result.Networks)
                WifiNetworks.Add(new WiFiNetworkRow(n.Ssid, n.Bssid ?? "—", n.SignalPercent, n.SignalQuality,
                    n.Channel == 0 ? "—" : n.Channel.ToString(), n.Band.Length == 0 ? "—" : n.Band,
                    n.Authentication, n.Encryption, n.IsConnected));
            foreach (var c in result.ChannelLoads)
                ChannelLoads.Add(c);
            WifiStatusText = result.Networks.Count == 0
                ? "Scan finished: no networks found."
                : $"{result.Networks.Count} network(s). Congested channels: {(result.CongestedChannels.Count == 0 ? "none" : string.Join(", ", result.CongestedChannels.Select(c => $"{c.Channel} ({c.LoadText})")))}";
        }
        finally { WifiBusy = false; }
    }

    // ---- GeoIP ----
    [ObservableProperty] private string _geoIpInput = "";
    [ObservableProperty] private bool _geoBusy;
    [ObservableProperty] private string _geoStatusText = "Public IPs are resolved via ip-api.com; private ranges are labelled locally.";

    public ObservableCollection<GeoIpInfo> GeoResults { get; } = [];

    [RelayCommand]
    private async Task GeoLookupAsync()
    {
        if (GeoBusy) return;
        var input = GeoIpInput.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            _notifier.ShowToast("Enter one IP address or several separated by commas.", "Warning");
            return;
        }
        GeoBusy = true;
        GeoStatusText = "Looking up…";
        try
        {
            var addresses = input.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var results = addresses.Length == 1
                ? [await _geoIp.LookupAsync(addresses[0])]
                : await _geoIp.LookupBatchAsync(addresses);
            GeoResults.Clear();
            foreach (var r in results) GeoResults.Add(r);
            GeoStatusText = $"{results.Count} address(es) resolved.";
        }
        catch (Exception ex)
        {
            GeoStatusText = "GeoIP lookup failed: " + ex.Message;
        }
        finally { GeoBusy = false; }
    }

    /// <summary>Geo-annotate the hops of the most recent traceroute in the current session store.</summary>
    [RelayCommand]
    private async Task GeoFromLastTraceAsync()
    {
        if (GeoBusy) return;
        GeoBusy = true;
        GeoStatusText = "Collecting traceroute hops…";
        try
        {
            var sessions = await App.GetService<ISessionStore>().ListSessionsAsync(new SessionFilter(null, null, null, null, 10));
            foreach (var session in sessions)
            {
                var detail = await App.GetService<ISessionStore>().GetSessionDetailAsync(session.Id);
                var ips = detail?.Traceroutes.SelectMany(t => t.Hops)
                    .Where(h => h.Address is not null && IPAddress.TryParse(h.Address, out _))
                    .Select(h => h.Address!)
                    .Distinct().Take(100).ToList();
                if (ips is not { Count: > 0 }) continue;
                var results = await _geoIp.LookupBatchAsync(ips);
                GeoResults.Clear();
                foreach (var r in results) GeoResults.Add(r);
                GeoStatusText = $"{results.Count} traceroute hop(s) resolved.";
                _notifier.SetStatus("Traceroute hops geo-annotated.");
                return;
            }
            GeoStatusText = "No traceroute hops found in recent sessions — run a trace first.";
        }
        catch (Exception ex)
        {
            GeoStatusText = "GeoIP lookup failed: " + ex.Message;
        }
        finally { GeoBusy = false; }
    }
}

public sealed record DnsAnswerRow(string Value, string RecordType);

public sealed record WiFiNetworkRow(string Ssid, string Bssid, int SignalPercent, string SignalQuality,
    string Channel, string Band, string Authentication, string Encryption, bool IsConnected)
{
    public string SignalText => $"{SignalPercent}% ({SignalQuality})";
    public string ConnectedText => IsConnected ? "● connected" : "";
}
