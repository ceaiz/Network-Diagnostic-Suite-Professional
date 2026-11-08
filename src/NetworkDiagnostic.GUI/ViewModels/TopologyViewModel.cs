using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class TopologyViewModel : ObservableObject
{
    private readonly INetworkInventoryService _inventory;
    private readonly ILanDiscoveryService _lan;
    private readonly ITopologyService _topology;
    private readonly IPingService _ping;
    private readonly IUiNotifier _notifier;
    private readonly DispatcherTimer _liveTimer;
    private TopologyGraph? _graph;
    private bool _pinging;

    public TopologyViewModel(INetworkInventoryService inventory, ILanDiscoveryService lan,
        ITopologyService topology, IPingService ping, IUiNotifier notifier)
    {
        _inventory = inventory; _lan = lan; _topology = topology; _ping = ping; _notifier = notifier;
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _liveTimer.Tick += async (_, _) => await PingAllNodesAsync();
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Click Refresh to discover local devices (maximum 254 IPv4 candidates).";
    [ObservableProperty] private string _selectedNodeDetails = "";
    [ObservableProperty] private bool _livePing;

    public ObservableCollection<string> NodeSummaries { get; } = [];

    partial void OnLivePingChanged(bool value)
    {
        if (value)
        {
            if (_graph is null) { StatusText = "Run Refresh first, then enable live ping."; LivePing = false; return; }
            _liveTimer.Start();
            StatusText = "Live ping active — every node is probed every 3 s; latencies update on the map.";
            _ = PingAllNodesAsync();
        }
        else
        {
            _liveTimer.Stop();
            StatusText = "Live ping stopped.";
        }
    }

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken ct)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            StatusText = "Collecting inventory and scanning the local subnet…";
            var inventory = await _inventory.CollectAsync(includeWifi: true, resolvePublicIp: false, ct);
            var hosts = await _lan.DiscoverAsync(600, 32, ct);
            var graph = await _topology.BuildAsync(inventory, hosts, ct);
            _graph = graph;
            NodeSummaries.Clear();
            foreach (var node in graph.Nodes)
                NodeSummaries.Add($"{node.Kind,-10} {node.IpAddress,-16} {(node.Reachable ? "reachable" : "unknown")} {node.Label}");
            GraphReady?.Invoke(this, graph);
            StatusText = $"Topology built: {graph.Nodes.Count} node(s), {graph.Edges.Count} link(s). "
                + "Solid links are measured; dashed links are inferred. Devices now hang off the gateway like in a real switched LAN. "
                + "Enable Live ping to keep latencies fresh.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = "Discovery failed: " + ex.Message;
            _notifier.ShowToast("Topology discovery failed: " + ex.Message, "Warning");
        }
        finally { IsBusy = false; }
    }

    /// <summary>v1.2.0: actively verifies the gateway and pings every node, refreshing latencies in place.</summary>
    private async Task PingAllNodesAsync()
    {
        if (_graph is null || _pinging) return;
        _pinging = true;
        try
        {
            var nodes = _graph.Nodes.ToList();
            var tasks = nodes.Select(async node =>
            {
                if (node.IpAddress is null or "unknown" or "?") return node;
                try
                {
                    var result = await _ping.PingOnceAsync(node.IpAddress, 900, CancellationToken.None);
                    var ok = result.Statistics.Received > 0;
                    return node with { Reachable = ok, LatencyMs = ok ? result.Statistics.AverageMs : null };
                }
                catch (Exception) { return node; }
            }).ToList();
            var updated = await Task.WhenAll(tasks);
            _graph = _graph with { Nodes = updated, BuiltAt = DateTimeOffset.UtcNow };
            GraphReady?.Invoke(this, _graph);
        }
        catch (Exception) { /* live ping is best-effort */ }
        finally { _pinging = false; }
    }

    public void SelectNode(TopologyNode node)
    {
        SelectedNodeDetails = $"{node.Label}\nIP: {node.IpAddress}\nType: {node.Kind}\nStatus: {(node.Reachable ? "reachable" : "not verified")}"
            + (node.MacAddress is null ? "" : $"\nMAC: {node.MacAddress}")
            + (node.LatencyMs.HasValue ? $"\nLatency: {node.LatencyMs:F1} ms" : "");
    }

    public event EventHandler<TopologyGraph>? GraphReady;
}
