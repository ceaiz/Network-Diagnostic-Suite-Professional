using System.Windows.Controls;
using System.IO;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class TopologyPage : UserControl
{
    private readonly TopologyViewModel _viewModel;

    public TopologyPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<TopologyViewModel>();
        DataContext = _viewModel;
        Topology.NodeSelected += (_, node) => _viewModel.SelectNode(node);
        _viewModel.GraphReady += (_, graph) => Dispatcher.BeginInvoke(() => Topology.SetGraph(graph, "Network topology (discovered devices only)"));
        _viewModel.NodeLiveStatus += (_, status) => Dispatcher.BeginInvoke(() =>
            Topology.UpdateNodeStatus(status.NodeId, status.Online, status.LatencyMs));
        _viewModel.TopologyExportRequested += (_, run) => Dispatcher.BeginInvoke(() =>
            Topology.ExportTo(Path.Combine(OutputPaths.EnsureSection(run, ExportSection.Topology),
                $"topology_map_{DateTime.Now:yyyyMMdd_HHmmss}.png")));
    }
}
