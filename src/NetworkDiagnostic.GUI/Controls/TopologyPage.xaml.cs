using System.Windows.Controls;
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
    }
}
