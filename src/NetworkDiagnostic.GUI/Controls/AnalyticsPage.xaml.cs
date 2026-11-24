using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class AnalyticsPage : UserControl
{
    private readonly AnalyticsViewModel _viewModel;
    private bool _subscribed;

    public AnalyticsPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<AnalyticsViewModel>();
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // v2.5 audit fix: the view model is a DI singleton while this page is
    // re-created per navigation — subscribing in the constructor leaked one
    // handler (and this page) per visit. Subscribe on Loaded, unsubscribe on
    // Unloaded, guarded so a re-Loaded page never double-subscribes.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        _viewModel.BarsReady += OnBarsReady;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        _viewModel.BarsReady -= OnBarsReady;
    }

    private void OnBarsReady(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RenderBars);

    private void RenderBars()
    {
        if (_viewModel.ComponentBars.Count > 0)
            ComponentsChart.SetBars("Quality components (0-100)", "Score",
                _viewModel.ComponentBars.Select(c => (c.Label, c.Value)).ToList(), 0, 100);
        else
            ComponentsChart.Clear("Quality components");
    }
}
