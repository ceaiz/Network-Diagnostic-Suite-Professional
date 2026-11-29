using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class HistoryPage : UserControl
{
    private readonly HistoryViewModel _viewModel;
    private bool _subscribed;

    public HistoryPage()
    {
        InitializeComponent();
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
        // v3.0.0: the ChartPanel adapter — VM points become model specs
        // (stable ids, palette colours, Unix-second X); the view builds
        // the shared model and renders it.
        SpeedChart.Title = Services.LocalizationService.Get("Str.History.SpeedChartTitle", "Speed test history (Mbps)");
        SpeedChart.Specs =
        [
            Spec("download", "Download", 0, chart.Download),
            Spec("upload", "Upload", 1, chart.Upload),
            Spec("download-avg", "Download (7-day avg)", 2, chart.WeeklyAverageDownload),
            Spec("upload-avg", "Upload (7-day avg)", 3, chart.WeeklyAverageUpload),
        ];
        SpeedChart.Options = new ChartPanelOptions(NonNegativeY: true);
        return;

        static ChartSeriesSpec Spec(string id, string title, int colorIndex,
            IEnumerable<(DateTimeOffset Time, double Value)> points) =>
            new(id, title, ChartPalette.SeriesHexAt(colorIndex), ChartSeriesKind.Line,
                points.Select(p => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                    p.Time.ToUnixTimeSeconds(), p.Value)).ToList());
    }
}
