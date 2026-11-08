using System.Collections.ObjectModel;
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
    private TopologyGraph? _graph;
    private CancellationTokenSource? _livePingCts;

    public TopologyViewModel(INetworkInventoryService inventory, ILanDiscoveryService lan,
        ITopologyService topology, IPingService ping, IUiNotifier notifier)
    {
        _inventory = inventory; _lan = lan; _topology = topology; _ping = ping; _notifier = notifier;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Click Refresh to discover local devices (maximum 254 IPv4 candidates).";
    [ObservableProperty] private string _selectedNodeDetails = "";
    [ObservableProperty] private bool _livePingEnabled;

    public ObservableCollection<string> NodeSummaries { get; } = [];

    partial void OnLivePingEnabledChanged(bool value)
    {
        if (value) StartLivePing();
        else StopLivePing();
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
            StatusText = $"Topology built: {graph.Nodes.Count} node(s), {graph.Edges.Count} link(s). Solid links are measured; dashed links are inferred."
                + (LivePingEnabled ? " Live ping is running." : " Enable 'Live ping devices' for continuous latency updates.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = "Discovery failed: " + ex.Message;
            _notifier.ShowToast("Topology discovery failed: " + ex.Message, "Warning");
        }
        finally { IsBusy = false; }
    }

    public void SelectNode(TopologyNode node)
    {
        SelectedNodeDetails = $"{node.Label}\nIP: {node.IpAddress}\nType: {node.Kind}\nStatus: {(node.Reachable ? "reachable" : "not verified")}"
            + (node.MacAddress is null ? "" : $"\nMAC: {node.MacAddress}")
            + (node.LatencyMs.HasValue ? $"\nLatency: {node.LatencyMs:F1} ms" : "");
    }

    /// <summary>
    /// Continuous round-robin pinging of every LAN device on the map. One cycle pings all
    /// devices with bounded concurrency (8 at a time, 700 ms timeout), then waits 4 s and
    /// repeats while the toggle is on. Latency updates re-render the graph.
    /// </summary>
    private void StartLivePing()
    {
        StopLivePing();
        if (_graph is null)
        {
            StatusText = "Run 'Refresh discovery' first — there is nothing to ping yet.";
            LivePingEnabled = false;
            return;
        }
        _livePingCts = new CancellationTokenSource();
        var ct = _livePingCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var graph = _graph;
                    if (graph is null) break;
                    var targets = graph.Nodes
                        .Where(n => n.Kind is "LanDevice" or "Gateway" && !string.IsNullOrEmpty(n.IpAddress))
                        .ToList();
                    if (targets.Count == 0) break;

                    using var throttle = new SemaphoreSlim(8);
                    var tasks = targets.Select(async node =>
                    {
                        try
                        {
                            await throttle.WaitAsync(ct);
                            try
                            {
                                var result = await _ping.PingOnceAsync(node.IpAddress, 700, ct);
                                var reachable = result.Statistics.Received > 0;
                                var latency = reachable ? result.Statistics.AverageMs : null;
                                UpdateNode(graph, node.Id, reachable, latency);
                            }
                            finally { throttle.Release(); }
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception) { /* a dead device must never break the loop */ }
                    });
                    await Task.WhenAll(tasks);

                    App.Current.Dispatcher.Invoke(() =>
                    {
                        GraphReady?.Invoke(this, graph);
                        StatusText = $"Live ping: {targets.Count} device(s) refreshed at {DateTime.Now:HH:mm:ss}.";
                    });
                    await Task.Delay(4000, ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception) { try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { break; } }
            }
        }, CancellationToken.None);
    }

    private static void UpdateNode(TopologyGraph graph, string nodeId, bool reachable, double? latency)
    {
        // TopologyNode is a record: replace it in place inside the same list instance the view holds.
        var nodes = (List<TopologyNode>)graph.Nodes;
        var index = nodes.FindIndex(n => n.Id == nodeId);
        if (index >= 0)
            nodes[index] = nodes[index] with { Reachable = reachable, LatencyMs = latency };
    }

    private void StopLivePing()
    {
        try { _livePingCts?.Cancel(); } catch { }
        _livePingCts?.Dispose();
        _livePingCts = null;
    }

    public event EventHandler<TopologyGraph>? GraphReady;
}
