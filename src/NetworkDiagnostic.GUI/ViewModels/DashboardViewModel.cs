using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.GUI.Services;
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
                RecentEvents.Insert(0, new EventRow(e.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), e.SeverityName, e.CategoryName, e.Message));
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
#pragma warning disable CA1822 // [RelayCommand] methods must be instance members for the generated command property.
    [RelayCommand]
    private void RunDiagnostics() => App.GetService<MainViewModel>().NavigateTo(1);
#pragma warning restore CA1822

    private static void Push(List<double> history, double value)
    {
        history.Add(value);
        while (history.Count > 30) history.RemoveAt(0);
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _lastRefreshed = LocalizationService.Get("Str.Vm.Dashboard.NotRefreshedYet", "Not refreshed yet");
    [ObservableProperty] private string _emptyMessage = LocalizationService.Get("Str.Vm.Dashboard.EmptyInitial", "Click Refresh to collect a live snapshot of your network.");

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
            TopCards.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardInternet", "INTERNET"), snapshot.IPv4Internet == true ? LocalizationService.Get("Str.Vm.Dashboard.Reachable", "Reachable") : LocalizationService.Get("Str.Vm.Dashboard.NoIcmpReply", "No ICMP reply"),
                snapshot.IPv4Internet == true ? "Good" : "Warning", LocalizationService.Get("Str.Vm.Dashboard.IcmpProbeDetail", "ICMP probe to 1.1.1.1 (IPv4)"), [.. _latencyHistory]));
            TopCards.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardGateway", "GATEWAY"), gateway ?? LocalizationService.Get("Str.Vm.Dashboard.NotDetected", "Not detected"),
                gatewayPing is { Statistics.Received: > 0 } ? "Good" : "Warning",
                gatewayPing is null ? LocalizationService.Get("Str.Vm.Dashboard.NoGatewayFound", "No gateway found") : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.AvgMs", "Avg {0:F1} ms"), gatewayPing.Statistics.AverageMs), [.. _gatewayHistory]));
            TopCards.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardDns", "DNS"), dns.Success ? LocalizationService.Get("Str.Vm.Dashboard.Ok", "OK") : LocalizationService.Get("Str.Vm.Dashboard.Failed", "Failed"), dns.Success ? "Good" : "Warning",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.ResolverMs", "{0} · {1:F0} ms"), dns.Resolver, dns.ElapsedMs), [.. _dnsHistory]));
            TopCards.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardLatency", "LATENCY"), internetPing.Statistics.AverageMs is { } avgTop ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.MsValue", "{0:F1} ms"), avgTop) : LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A"),
                internetPing.Statistics.AverageMs is > 150 ? "Warning" : internetPing.Statistics.AverageMs is null ? "Neutral" : "Good",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.MinMax", "Min {0:F1} · Max {1:F1} ms"), internetPing.Statistics.MinMs, internetPing.Statistics.MaxMs), [.. _latencyHistory]));
            TopCards.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardLoss", "LOSS"), string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.PercentValue", "{0:F1}%"), internetPing.Statistics.PacketLossPercent),
                internetPing.Statistics.PacketLossPercent >= 5 ? "Critical" : internetPing.Statistics.PacketLossPercent >= 2 ? "Warning" : "Good",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.Replies", "{0}/{1} replies"), internetPing.Statistics.Received, internetPing.Statistics.Sent), [.. _lossHistory]));
            var uptime = _refreshCount == 0 ? 0 : _internetUpCount * 100.0 / _refreshCount;
            TopCards.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardUptime", "UPTIME"), $"{uptime:F0}%", uptime >= 99 ? "Good" : uptime >= 90 ? "Warning" : "Critical",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.InternetReachableIn", "Internet reachable in {0}/{1} dashboard snapshots"), _internetUpCount, _refreshCount)));
            // Widget order (v2.1.0): the user's saved headline-card order wins
            // over the canonical build order; unknown cards keep their place.
            var orderedTop = Core.Utils.WidgetOrder.Apply(TopCards.ToList(), c => c.Title, _settings.Current.DashboardWidgetOrder);
            TopCards.Clear();
            foreach (var card in orderedTop) TopCards.Add(card);
            HasData = true;

            Stats.Clear();
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardInternet", "INTERNET"), snapshot.IPv4Internet == true ? LocalizationService.Get("Str.Vm.Dashboard.Reachable", "Reachable") : LocalizationService.Get("Str.Vm.Dashboard.NoIcmpReply", "No ICMP reply"),
                snapshot.IPv4Internet == true ? "Good" : "Warning", LocalizationService.Get("Str.Vm.Dashboard.IcmpProbeDetail", "ICMP probe to 1.1.1.1 (IPv4)")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardDefaultGateway", "DEFAULT GATEWAY"), gateway ?? LocalizationService.Get("Str.Vm.Dashboard.NotDetected", "Not detected"),
                gatewayPing is { Statistics.Received: > 0 } ? "Good" : "Warning",
                gatewayPing is null ? LocalizationService.Get("Str.Vm.Dashboard.NoGatewayFound", "No gateway found") : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.AvgMs", "Avg {0:F1} ms"), gatewayPing.Statistics.AverageMs)));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardDnsStatus", "DNS STATUS"), dns.Success ? LocalizationService.Get("Str.Vm.Dashboard.Ok", "OK") : LocalizationService.Get("Str.Vm.Dashboard.Failed", "Failed"), dns.Success ? "Good" : "Warning",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.ResolverMs", "{0} · {1:F0} ms"), dns.Resolver, dns.ElapsedMs)));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardPublicIp", "PUBLIC IP"), snapshot.PublicIp ?? LocalizationService.Get("Str.Vm.Dashboard.NotAvailable", "Not available"), snapshot.PublicIp is null ? "Warning" : "Info",
                snapshot.PublicIpError ?? LocalizationService.Get("Str.Vm.Dashboard.ViaIpify", "via api.ipify.org")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardLocalIp", "LOCAL IP"), snapshot.Adapters.Where(a => a.Status == "Up").SelectMany(a => a.IPv4).FirstOrDefault() ?? LocalizationService.Get("Str.Vm.Dashboard.NotAvailable", "Not available"), "Info",
                snapshot.Adapters.FirstOrDefault(a => a.Status == "Up")?.Name ?? LocalizationService.Get("Str.Vm.Dashboard.NoActiveAdapter", "No active adapter")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardActiveAdapter", "ACTIVE ADAPTER"), snapshot.Adapters.Count(a => a.Status == "Up").ToString(CultureInfo.CurrentCulture), "Info",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.TotalAdapters", "{0} total adapter(s)"), snapshot.Adapters.Count)));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardAvgLatency", "AVG LATENCY"), internetPing.Statistics.AverageMs is { } avgStat ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.MsValue", "{0:F1} ms"), avgStat) : LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A"),
                internetPing.Statistics.AverageMs is > 150 ? "Warning" : internetPing.Statistics.AverageMs is null ? "Neutral" : "Good",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.MinMax", "Min {0:F1} · Max {1:F1} ms"), internetPing.Statistics.MinMs, internetPing.Statistics.MaxMs)));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardJitter", "JITTER"), internetPing.Statistics.JitterMs is { } jitStat ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.MsValue", "{0:F1} ms"), jitStat) : LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A"),
                internetPing.Statistics.JitterMs is > 30 ? "Warning" : "Good",
                LocalizationService.Get("Str.Vm.Dashboard.JitterDetail", "Mean absolute consecutive RTT difference")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardPacketLoss", "PACKET LOSS"), string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.PercentValue", "{0:F1}%"), internetPing.Statistics.PacketLossPercent),
                internetPing.Statistics.PacketLossPercent >= 5 ? "Critical" : internetPing.Statistics.PacketLossPercent >= 2 ? "Warning" : "Good",
                string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.Replies", "{0}/{1} replies"), internetPing.Statistics.Received, internetPing.Statistics.Sent)));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardHttpResponse", "HTTP RESPONSE"), string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.HttpMs", "{0:F0} ms"), http.TotalMs), http.Success ? "Good" : "Warning",
                http.Success ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.StatusTls", "Status {0} · TLS {1}"), http.StatusCode, http.TlsVersion) : http.Error ?? LocalizationService.Get("Str.Vm.Dashboard.ProbeFailed", "Probe failed")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardDownloadSpeed", "DOWNLOAD SPEED"), snapshot.BandwidthPlaceholder(), "Neutral", LocalizationService.Get("Str.Vm.Dashboard.RunBandwidthDetail", "Run the bandwidth test in Diagnostics")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardNetworkQuality", "NETWORK QUALITY"), $"{score}/100", score >= 75 ? "Good" : score >= 50 ? "Warning" : "Critical",
                LocalizationService.Get("Str.Vm.Dashboard.QualityDetail", "Configurable weighted score")));
            Stats.Add(new StatItem(LocalizationService.Get("Str.Vm.Dashboard.CardMonitoringTargets", "MONITORING TARGETS"), LocalizationService.Get("Str.Vm.Dashboard.TargetsValue", "1.1.1.1 + gateway"), "Info", LocalizationService.Get("Str.Vm.Dashboard.TargetsDetail", "Start live monitoring for continuous checks")));
            var orderedStats = Core.Utils.WidgetOrder.Apply(Stats.ToList(), c => c.Title, _settings.Current.DashboardWidgetOrder);
            Stats.Clear();
            foreach (var card in orderedStats) Stats.Add(card);

            if (RecentEvents.Count == 0)
            {
                var recent = await _events.QueryAsync(from: DateTimeOffset.Now.AddDays(-7), to: null, severity: null, category: null, searchText: null, limit: 8);
                foreach (var e in recent.OrderBy(e => e.Timestamp))
                    RecentEvents.Add(new EventRow(e.Timestamp.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture), e.SeverityName, e.CategoryName, e.Message));
            }
            LastRefreshed = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.UpdatedAt", "Updated {0}"), DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture));
            EmptyMessage = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            EmptyMessage = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Dashboard.SnapshotFailed", "Snapshot failed: {0}"), ex.Message);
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
    public static string BandwidthPlaceholder(this NetworkInventory _) => LocalizationService.Get("Str.Vm.Dashboard.NotMeasured", "Not measured");
}
