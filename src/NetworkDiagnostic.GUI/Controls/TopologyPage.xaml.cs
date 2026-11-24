using System.Windows;
using System.Windows.Controls;
using System.IO;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class TopologyPage : UserControl
{
    private readonly TopologyViewModel _viewModel;
    private bool _subscribed;

    public TopologyPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<TopologyViewModel>();
        DataContext = _viewModel;
        Topology.NodeSelected += OnNodeSelected;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // v2.5 audit fix: the view model is a DI singleton while this page is
    // re-created per navigation — subscribing in the constructor leaked one
    // handler set (and this page) per visit. Subscribe on Loaded, unsubscribe
    // on Unloaded, guarded so a re-Loaded page never double-subscribes.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        _viewModel.GraphReady += OnGraphReady;
        _viewModel.NodeLiveStatus += OnNodeLiveStatus;
        _viewModel.TopologyExportRequested += OnTopologyExportRequested;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        _viewModel.GraphReady -= OnGraphReady;
        _viewModel.NodeLiveStatus -= OnNodeLiveStatus;
        _viewModel.TopologyExportRequested -= OnTopologyExportRequested;
    }

    private void OnNodeSelected(object? sender, TopologyNode node) => _viewModel.SelectNode(node);

    private void OnGraphReady(object? sender, TopologyGraph graph) =>
        Dispatcher.BeginInvoke(() => Topology.SetGraph(graph, "Network topology (discovered devices only)"));

    private void OnNodeLiveStatus(object? sender, (string NodeId, bool Online, double? LatencyMs) status) =>
        Dispatcher.BeginInvoke(() => Topology.UpdateNodeStatus(status.NodeId, status.Online, status.LatencyMs));

    private void OnTopologyExportRequested(object? sender, string run) =>
        Dispatcher.BeginInvoke(() =>
            Topology.ExportTo(Path.Combine(OutputPaths.EnsureSection(run, ExportSection.Topology),
                $"topology_map_{DateTime.Now:yyyyMMdd_HHmmss}.png")));
}
