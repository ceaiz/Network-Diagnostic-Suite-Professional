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
    private readonly IUiNotifier _notifier;

    public TopologyViewModel(INetworkInventoryService inventory, ILanDiscoveryService lan,
        ITopologyService topology, IUiNotifier notifier)
    {
        _inventory = inventory; _lan = lan; _topology = topology; _notifier = notifier;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Click Refresh to discover local devices (maximum 254 IPv4 candidates).";
    [ObservableProperty] private string _selectedNodeDetails = "";

    public ObservableCollection<string> NodeSummaries { get; } = [];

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
            NodeSummaries.Clear();
            foreach (var node in graph.Nodes)
            {
                var state = node.Kind switch
                {
                    "Internet" => "inferred upstream",
                    "Gateway" => node.Reachable ? "reachable" : "ARP only",
                    "LanDevice" => node.Reachable ? "reachable" : "no ping reply — ARP only",
                    _ => "this machine"
                };
                NodeSummaries.Add($"{node.Kind,-10} {node.IpAddress,-16} {state,-22} {node.Label}");
            }
            GraphReady?.Invoke(this, graph);
            var verified = graph.Edges.Count(e => e.Verified);
            StatusText = $"Topology built: {graph.Nodes.Count} node(s), {graph.Edges.Count} link(s) — {verified} verified (solid), {graph.Edges.Count - verified} inferred (dashed). Firewalled devices appear as 'ARP only'.";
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

    public event EventHandler<TopologyGraph>? GraphReady;
}
