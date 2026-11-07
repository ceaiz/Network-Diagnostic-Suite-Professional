using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class AnalyticsPage : UserControl
{
    private readonly AnalyticsViewModel _viewModel;

    public AnalyticsPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<AnalyticsViewModel>();
        DataContext = _viewModel;
        _viewModel.BarsReady += (_, _) => Dispatcher.BeginInvoke(RenderBars);
    }

    private void RenderBars()
    {
        if (_viewModel.ComponentBars.Count > 0)
            ComponentsChart.SetBars("Quality components (0-100)", "Score",
                _viewModel.ComponentBars.Select(c => (c.Label, c.Value)).ToList(), 0, 100);
        else
            ComponentsChart.Clear("Quality components");
    }
}
