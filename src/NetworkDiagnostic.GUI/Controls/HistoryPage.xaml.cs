using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.Controls;

public partial class HistoryPage : UserControl
{
    private readonly HistoryViewModel _viewModel;
    private bool _subscribed;

    public HistoryPage()
    {
        InitializeComponent();
        SpeedChart.StateKey = "History.Speed"; // v2.9.0: survives navigation
        _viewModel = App.GetService<HistoryViewModel>();
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
    }

    // Same Loaded/Unloaded subscription pattern as the other pages: the view
    // model is a DI singleton while the page is re-created per navigation.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        _viewModel.SpeedChartReady += OnSpeedChartReady;
        RenderSpeedChart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        _viewModel.SpeedChartReady -= OnSpeedChartReady;
    }

    private void OnSpeedChartReady(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(RenderSpeedChart);

    private void RenderSpeedChart()
    {
        var chart = _viewModel.SpeedChart;
        if (chart is null) return;
        SpeedChart.SetTimeSeries(
            Services.LocalizationService.Get("Str.History.SpeedChartTitle", "Speed test history (Mbps)"),
            "Mbps",
            [
                new TimeSeries("Download", [.. chart.Download.Select(p => new TimePoint(p.Time, p.Value))]),
                new TimeSeries("Upload", [.. chart.Upload.Select(p => new TimePoint(p.Time, p.Value))]),
                new TimeSeries("Download (7-day avg)", [.. chart.WeeklyAverageDownload.Select(p => new TimePoint(p.Time, p.Value))]),
                new TimeSeries("Upload (7-day avg)", [.. chart.WeeklyAverageUpload.Select(p => new TimePoint(p.Time, p.Value))])
            ]);
    }
}
