using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>Network Tools hub (v1.2.0): advanced DNS lookup, subnet calculator,
/// Wi-Fi analyzer and public-IP geolocation.</summary>
public partial class ToolsViewModel : ObservableObject
{
    private readonly IDnsService _dns;
    private readonly IWifiAnalyzerService _wifi;
    private readonly IGeoIpService _geo;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;

    public ToolsViewModel(IDnsService dns, IWifiAnalyzerService wifi, IGeoIpService geo,
        ISettingsService settings, IUiNotifier notifier)
    {
        _dns = dns; _wifi = wifi; _geo = geo; _settings = settings; _notifier = notifier;
        ResolverOptions = ["System", .. _settings.Current.DnsResolvers.Where(r => !r.Equals("System", StringComparison.OrdinalIgnoreCase))];
        DnsName = "example.com";
        DnsType = "A";
        SelectedResolver = "1.1.1.1";
    }

    // ---- DNS lookup ------------------------------------------------------
    [ObservableProperty] private string _dnsName = "";
    [ObservableProperty] private string _dnsType = "A";
    [ObservableProperty] private string _selectedResolver = "1.1.1.1";
    [ObservableProperty] private bool _dnsBusy;

    public ObservableCollection<string> RecordTypes { get; } = ["A", "AAAA", "MX", "TXT", "NS", "CNAME", "PTR"];
    public ObservableCollection<string> ResolverOptions { get; }
    public ObservableCollection<string> DnsResults { get; } = [];

    [RelayCommand]
    private async Task DnsLookupAsync(CancellationToken ct)
    {
        var hostCheck = InputValidator.ValidateHost(DnsName);
        if (!hostCheck.Valid && RecordTypes.Contains(DnsType) is false)
        {
            _notifier.ShowToast(hostCheck.Error, "Warning");
            return;
        }
        DnsBusy = true;
        DnsResults.Clear();
        try
        {
            var resolver = SelectedResolver.Equals("System", StringComparison.OrdinalIgnoreCase) ? null : SelectedResolver;
            // The OS stub resolver only answers A/AAAA; other record types need a real resolver.
            if (resolver is null && DnsType is not ("A" or "AAAA"))
                resolver = "1.1.1.1";
            var answer = await _dns.QueryAsync(DnsName.Trim(), DnsType, resolver, _settings.Current.DnsTimeoutMs, ct);
            DnsResults.Add($"Query   : {answer.Name}  ({answer.RecordType})  via {answer.Resolver}");
            DnsResults.Add($"Status  : {(answer.Success ? "SUCCESS" : "FAILED")}  ·  {answer.ElapsedMs:F1} ms");
            if (answer.Answers.Count > 0)
                foreach (var a in answer.Answers) DnsResults.Add($"Answer  : {a}");
            if (answer.Error is not null) DnsResults.Add($"Error   : {answer.Error}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DnsResults.Add("Lookup failed: " + ex.Message); }
        finally { DnsBusy = false; }
    }

    // ---- Subnet calculator -------------------------------------------------
    [ObservableProperty] private string _subnetInput = "192.168.1.10/24";
    [ObservableProperty] private string _subnetResultText = "";
    [ObservableProperty] private string _subnetError = "";

    [RelayCommand]
    private void ComputeSubnet()
    {
        SubnetError = "";
        SubnetResultText = "";
        var (valid, error, info) = SubnetCalculator.Compute(SubnetInput);
        if (!valid || info is null) { SubnetError = error; return; }
        SubnetResultText =
            $"Network     : {info.Network}/{info.PrefixLength}\n" +
            $"Mask        : {info.Mask}  ({info.BinMask})\n" +
            $"Wildcard    : {info.Wildcard}\n" +
            $"Broadcast   : {info.Broadcast}\n" +
            $"Host range  : {info.FirstHost} … {info.LastHost}\n" +
            $"Addresses   : {info.TotalAddresses:N0} total · {info.UsableHosts:N0} usable\n" +
            $"Class       : {info.NetworkClass} · {(info.IsPrivate ? "Private (RFC1918)" : "Public range")}";
    }

    // ---- Wi-Fi analyzer ------------------------------------------------------
    [ObservableProperty] private bool _wifiBusy;
    [ObservableProperty] private string _wifiStatus = "Click Scan to list nearby networks (netsh based, Windows only).";

    public ObservableCollection<WifiRow> WifiNetworks { get; } = [];

    [RelayCommand]
    private async Task ScanWifiAsync(CancellationToken ct)
    {
        WifiBusy = true;
        WifiNetworks.Clear();
        try
        {
            var result = await _wifi.ScanAsync(ct);
            if (!result.Success)
            {
                WifiStatus = result.Error ?? "Wi-Fi scan failed.";
                return;
            }
            foreach (var n in result.Networks.OrderByDescending(n => n.SignalPercent))
                WifiNetworks.Add(new WifiRow(n.Ssid, n.Bssid, n.Channel.ToString(), $"{n.SignalPercent}%", n.Band, n.Authentication));
            WifiStatus = $"{WifiNetworks.Count} BSSID(s) seen. Channel congestion: {result.Congestion}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { WifiStatus = "Wi-Fi scan failed: " + ex.Message; }
        finally { WifiBusy = false; }
    }

    // ---- Geolocation -----------------------------------------------------------
    [ObservableProperty] private string _geoInput = "";
    [ObservableProperty] private bool _geoBusy;
    [ObservableProperty] private string _geoStatus = "Enter one or more public IP addresses (comma separated).";

    public ObservableCollection<string> GeoResults { get; } = [];

    [RelayCommand]
    private async Task GeoLookupAsync(CancellationToken ct)
    {
        var ips = GeoInput.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ips.Length == 0) { _notifier.ShowToast("Enter at least one IP address.", "Warning"); return; }
        foreach (var ip in ips)
            if (!IPAddress.TryParse(ip, out _)) { _notifier.ShowToast($"'{ip}' is not a valid IP address.", "Warning"); return; }
        GeoBusy = true;
        GeoResults.Clear();
        try
        {
            var result = await _geo.LookupAsync(ips, ct);
            if (!result.Success) { GeoStatus = result.Error ?? "Lookup failed."; return; }
            foreach (var item in result.Items)
                GeoResults.Add($"{item.Ip,-18} {item.Country} · {item.City} · {item.Isp}");
            var missing = ips.Length - result.Items.Count;
            GeoStatus = $"{result.Items.Count} location(s) resolved." + (missing > 0 ? $" {missing} private/unknown address(es) skipped." : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { GeoStatus = "Geolocation failed: " + ex.Message; }
        finally { GeoBusy = false; }
    }
}

public sealed record WifiRow(string Ssid, string Bssid, string Channel, string Signal, string Band, string Auth);
