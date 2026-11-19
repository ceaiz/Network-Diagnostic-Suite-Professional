using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    private readonly INetworkInventoryService _inventory;
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly IHttpProbeService _http;
    private readonly IQualityScorer _scorer;
    private readonly ISettingsService _settings;
    private readonly EventRepository _events;
    private readonly IEventRecorder _eventRecorder;

    public DashboardViewModel(INetworkInventoryService inventory, IPingService ping, IDnsService dns,
        IHttpProbeService http, IQualityScorer scorer, ISettingsService settings,
        EventRepository events, IEventRecorder eventRecorder)
    {
        _inventory = inventory; _ping = ping; _dns = dns; _http = http; _scorer = scorer;
        _settings = settings; _events = events; _eventRecorder = eventRecorder;
        _autoRefresh = settings.Current.DashboardAutoRefresh;
        _eventRecorder.EventRecorded += async (_, e) =>
        {
            await App.Current.Dispatcher.InvokeAsync(() =>
            {
                RecentEvents.Insert(0, new EventRow(e.Timestamp.ToLocalTime().ToString("HH:mm:ss"), e.SeverityName, e.CategoryName, e.Message));
                while (RecentEvents.Count > 8) RecentEvents.RemoveAt(RecentEvents.Count - 1);
            });
        };
    }

    public ObservableCollection<StatItem> Stats { get; } = [];
    /// <summary>Headline status cards row (v2.0.0): Internet / Gateway / DNS / Latency / Loss / Uptime, with sparklines.</summary>
    public ObservableCollection<StatItem> TopCards { get; } = [];
    public ObservableCollection<EventRow> RecentEvents { get; } = [];

    /// <summary>Latency samples from dashboard refreshes, for the dashboard latency chart.</summary>
    public NetworkDiagnostic.Core.Time.TimeSeriesBuffer LatencySeries { get; } = new(600);

    private readonly List<double> _latencyHistory = [];
    private readonly List<double> _lossHistory = [];
    private readonly List<double> _gatewayHistory = [];
    private readonly List<double> _dnsHistory = [];
    private int _refreshCount;
    private int _internetUpCount;

    [ObservableProperty] private bool _hasData;

    /// <summary>Dashboard auto-refresh toggle (persisted as AppSettings.DashboardAutoRefresh).</summary>
    [ObservableProperty] private bool _autoRefresh = true;

    partial void OnAutoRefreshChanged(bool value)
    {
        var current = _settings.Current;
        if (current.DashboardAutoRefresh != value)
        {
            current.DashboardAutoRefresh = value;
            _settings.Save(current);
        }
    }

    /// <summary>Empty-state CTA: jump to the Diagnostics page and let the user run a full run there.</summary>
    [RelayCommand]
    private void RunDiagnostics() => App.GetService<MainViewModel>().NavigateTo(1);

    private static void Push(List<double> history, double value)
    {
        history.Add(value);
        while (history.Count > 30) history.RemoveAt(0);
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _lastRefreshed = "Not refreshed yet";
    [ObservableProperty] private string _emptyMessage = "Click Refresh to collect a live snapshot of your network.";

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var snapshot = await _inventory.CollectAsync(includeWifi: true, resolvePublicIp: true, ct);
            var gateway = snapshot.DefaultGateway;
            var gatewayPing = gateway is null ? null : await _ping.PingAsync(gateway, 4, _settings.Current.PingTimeoutMs, _settings.Current.PingIntervalMs, ct);
            var internetPing = await _ping.PingAsync("1.1.1.1", 4, _settings.Current.PingTimeoutMs, _settings.Current.PingIntervalMs, ct);
            var dns = await _dns.QueryAsync("cloudflare.com", "A", null, _settings.Current.DnsTimeoutMs, ct);
            var http = await _http.ProbeAsync("https://www.cloudflare.com", _settings.Current.HttpTimeoutMs, ct);

            var input = new SessionAnalysisInput([internetPing], dns.Success ? [dns] : [], [], http.Success ? [http] : [], [], null, snapshot, []);
            var (score, _) = _scorer.Score(input, _settings.Current.ToWeights());

            _refreshCount++;
            if (snapshot.IPv4Internet == true) _internetUpCount++;
            if (internetPing.Statistics.AverageMs is { } avgMs)
            {
                Push(_latencyHistory, avgMs);
                LatencySeries.Add(DateTimeOffset.Now, avgMs);
            }
            Push(_lossHistory, internetPing.Statistics.PacketLossPercent);
            if (gatewayPing?.Statistics.AverageMs is { } gwMs) Push(_gatewayHistory, gwMs);
            if (dns.Success) Push(_dnsHistory, dns.ElapsedMs);

            TopCards.Clear();
            TopCards.Add(new StatItem("INTERNET", snapshot.IPv4Internet == true ? "Reachable" : "No ICMP reply",
                snapshot.IPv4Internet == true ? "Good" : "Warning", "ICMP probe to 1.1.1.1 (IPv4)", [.. _latencyHistory]));
            TopCards.Add(new StatItem("GATEWAY", gateway ?? "Not detected",
                gatewayPing is { Statistics.Received: > 0 } ? "Good" : "Warning",
                gatewayPing is null ? "No gateway found" : $"Avg {gatewayPing.Statistics.AverageMs:F1} ms", [.. _gatewayHistory]));
            TopCards.Add(new StatItem("DNS", dns.Success ? "OK" : "Failed", dns.Success ? "Good" : "Warning",
                $"{dns.Resolver} · {dns.ElapsedMs:F0} ms", [.. _dnsHistory]));
            TopCards.Add(new StatItem("LATENCY", internetPing.Statistics.AverageMs?.ToString("F1") + " ms" ?? "N/A",
                internetPing.Statistics.AverageMs is > 150 ? "Warning" : internetPing.Statistics.AverageMs is null ? "Neutral" : "Good",
                $"Min {internetPing.Statistics.MinMs:F1} · Max {internetPing.Statistics.MaxMs:F1} ms", [.. _latencyHistory]));
            TopCards.Add(new StatItem("LOSS", $"{internetPing.Statistics.PacketLossPercent:F1}%",
                internetPing.Statistics.PacketLossPercent >= 5 ? "Critical" : internetPing.Statistics.PacketLossPercent >= 2 ? "Warning" : "Good",
                $"{internetPing.Statistics.Received}/{internetPing.Statistics.Sent} replies", [.. _lossHistory]));
            var uptime = _refreshCount == 0 ? 0 : _internetUpCount * 100.0 / _refreshCount;
            TopCards.Add(new StatItem("UPTIME", $"{uptime:F0}%", uptime >= 99 ? "Good" : uptime >= 90 ? "Warning" : "Critical",
                $"Internet reachable in {_internetUpCount}/{_refreshCount} dashboard snapshots"));
            // Widget order (v2.1.0): the user's saved headline-card order wins
            // over the canonical build order; unknown cards keep their place.
            var orderedTop = Core.Utils.WidgetOrder.Apply(TopCards.ToList(), c => c.Title, _settings.Current.DashboardWidgetOrder);
            TopCards.Clear();
            foreach (var card in orderedTop) TopCards.Add(card);
            HasData = true;

            Stats.Clear();
            Stats.Add(new StatItem("INTERNET", snapshot.IPv4Internet == true ? "Reachable" : "No ICMP reply",
                snapshot.IPv4Internet == true ? "Good" : "Warning", "ICMP probe to 1.1.1.1 (IPv4)"));
            Stats.Add(new StatItem("DEFAULT GATEWAY", gateway ?? "Not detected",
                gatewayPing is { Statistics.Received: > 0 } ? "Good" : "Warning",
                gatewayPing is null ? "No gateway found" : $"Avg {gatewayPing.Statistics.AverageMs:F1} ms"));
            Stats.Add(new StatItem("DNS STATUS", dns.Success ? "OK" : "Failed", dns.Success ? "Good" : "Warning",
                $"{dns.Resolver} · {dns.ElapsedMs:F0} ms"));
            Stats.Add(new StatItem("PUBLIC IP", snapshot.PublicIp ?? "Not available", snapshot.PublicIp is null ? "Warning" : "Info",
                snapshot.PublicIpError ?? "via api.ipify.org"));
            Stats.Add(new StatItem("LOCAL IP", snapshot.Adapters.Where(a => a.Status == "Up").SelectMany(a => a.IPv4).FirstOrDefault() ?? "Not available", "Info",
                snapshot.Adapters.FirstOrDefault(a => a.Status == "Up")?.Name ?? "No active adapter"));
            Stats.Add(new StatItem("ACTIVE ADAPTER", snapshot.Adapters.Count(a => a.Status == "Up").ToString(), "Info",
                $"{snapshot.Adapters.Count} total adapter(s)"));
            Stats.Add(new StatItem("AVG LATENCY", internetPing.Statistics.AverageMs?.ToString("F1") + " ms" ?? "N/A",
                internetPing.Statistics.AverageMs is > 150 ? "Warning" : internetPing.Statistics.AverageMs is null ? "Neutral" : "Good",
                $"Min {internetPing.Statistics.MinMs:F1} · Max {internetPing.Statistics.MaxMs:F1} ms"));
            Stats.Add(new StatItem("JITTER", internetPing.Statistics.JitterMs?.ToString("F1") + " ms" ?? "N/A",
                internetPing.Statistics.JitterMs is > 30 ? "Warning" : "Good",
                "Mean absolute consecutive RTT difference"));
            Stats.Add(new StatItem("PACKET LOSS", $"{internetPing.Statistics.PacketLossPercent:F1}%",
                internetPing.Statistics.PacketLossPercent >= 5 ? "Critical" : internetPing.Statistics.PacketLossPercent >= 2 ? "Warning" : "Good",
                $"{internetPing.Statistics.Received}/{internetPing.Statistics.Sent} replies"));
            Stats.Add(new StatItem("HTTP RESPONSE", $"{http.TotalMs:F0} ms", http.Success ? "Good" : "Warning",
                http.Success ? $"Status {http.StatusCode} · TLS {http.TlsVersion}" : http.Error ?? "Probe failed"));
            Stats.Add(new StatItem("DOWNLOAD SPEED", snapshot.BandwidthPlaceholder(), "Neutral", "Run the bandwidth test in Diagnostics"));
            Stats.Add(new StatItem("NETWORK QUALITY", $"{score}/100", score >= 75 ? "Good" : score >= 50 ? "Warning" : "Critical",
                "Configurable weighted score"));
            Stats.Add(new StatItem("MONITORING TARGETS", "1.1.1.1 + gateway", "Info", "Start live monitoring for continuous checks"));
            var orderedStats = Core.Utils.WidgetOrder.Apply(Stats.ToList(), c => c.Title, _settings.Current.DashboardWidgetOrder);
            Stats.Clear();
            foreach (var card in orderedStats) Stats.Add(card);

            if (RecentEvents.Count == 0)
            {
                var recent = await _events.QueryAsync(from: DateTimeOffset.Now.AddDays(-7), to: null, severity: null, category: null, searchText: null, limit: 8);
                foreach (var e in recent.OrderBy(e => e.Timestamp))
                    RecentEvents.Add(new EventRow(e.Timestamp.ToLocalTime().ToString("MM-dd HH:mm:ss"), e.SeverityName, e.CategoryName, e.Message));
            }
            LastRefreshed = $"Updated {DateTime.Now:HH:mm:ss}";
            EmptyMessage = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            EmptyMessage = "Snapshot failed: " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Moves one headline widget one step left/right (v2.1.0) and
    /// persists the new order to settings (DashboardWidgetOrder).</summary>
    [RelayCommand]
    private void MoveCardLeft(string? title) => MoveCard(title, -1);

    [RelayCommand]
    private void MoveCardRight(string? title) => MoveCard(title, +1);

    private void MoveCard(string? title, int delta)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        var index = -1;
        for (var i = 0; i < TopCards.Count; i++)
            if (string.Equals(TopCards[i].Title, title, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        var target = index + delta;
        if (index < 0 || target < 0 || target >= TopCards.Count) return;
        TopCards.Move(index, target);
        try
        {
            _settings.Current.DashboardWidgetOrder = [.. TopCards.Select(c => c.Title)];
            _settings.Save(_settings.Current);
        }
        catch (Exception) { /* persisting the order is best-effort */ }
    }
}

public sealed record EventRow(string Time, string Severity, string Category, string Message)
{
    public string SeverityColor => Severity switch
    {
        "Critical" => "#E26666",
        "Warning" => "#D9A13B",
        "Informational" => "#5B9BD5",
        _ => "#37B26C"
    };
}

internal static class InventoryExtensions
{
    public static string BandwidthPlaceholder(this NetworkInventory _) => "Not measured";
}
