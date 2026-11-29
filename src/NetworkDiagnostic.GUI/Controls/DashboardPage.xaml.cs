using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class DashboardPage : UserControl
{
    private readonly DashboardViewModel _viewModel;
    private readonly DispatcherTimer _autoRefreshTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _subscribed;

    public DashboardPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<DashboardViewModel>();
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _autoRefreshTimer.Tick += OnAutoRefreshTick;
        _autoRefreshTimer.Start();
        RenderChart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Tick -= OnAutoRefreshTick;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DashboardViewModel.LastRefreshed) or nameof(DashboardViewModel.HasData))
            RenderChart();
    }

    private async void OnAutoRefreshTick(object? sender, EventArgs e)
    {
        if (_viewModel.AutoRefresh && !_viewModel.IsBusy)
            await _viewModel.RefreshAsync();
    }

    private void RenderChart()
    {
        // v3.0.0: ChartPanel adapter. The dashboard latency chart keeps
        // the min/avg/max band (150 ms warning threshold — the
        // AppSettings default; Monitoring reads the live setting), now
        // as a Band spec in the shared model.
        var snapshot = _viewModel.LatencySeries.Snapshot();
        var points = new List<NetworkDiagnostic.Core.Statistics.ChartPoint>(snapshot.Times.Length);
        for (var i = 0; i < snapshot.Times.Length; i++)
            points.Add(new NetworkDiagnostic.Core.Statistics.ChartPoint(snapshot.Times[i], snapshot.Values[i]));

        LatencyChart.Title = "Internet latency (ms)";
        if (points.Count >= 2)
        {
            var band = ChartSeriesMath.BucketBand(points, 60);
            LatencyChart.Specs =
            [
                new ChartSeriesSpec("latency", "Latency", ChartPalette.SeriesHexAt(0), ChartSeriesKind.Band,
                    band.Select(b => new NetworkDiagnostic.Core.Presentation.ChartPoint(b.Time.ToUnixTimeSeconds(), b.Avg)).ToList(),
                    band.Select(b => new NetworkDiagnostic.Core.Presentation.ChartPoint(b.Time.ToUnixTimeSeconds(), b.Min)).ToList(),
                    band.Select(b => new NetworkDiagnostic.Core.Presentation.ChartPoint(b.Time.ToUnixTimeSeconds(), b.Max)).ToList()),
            ];
        }
        else
        {
            LatencyChart.Specs =
            [
                new ChartSeriesSpec("latency", "Latency", ChartPalette.SeriesHexAt(0), ChartSeriesKind.Line,
                    points.Select(p => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                        p.Time.ToUnixTimeSeconds(), p.Value)).ToList()),
            ];
        }
        LatencyChart.Options = new ChartPanelOptions(
            NonNegativeY: true, Threshold: 150, ThresholdTitle: "Threshold 150");
    }
}

/// <summary>Inverts a boolean (used to disable Refresh while busy).</summary>
public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : value;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : value;
}

public sealed class BusyToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? "Working…" : "Refresh";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
