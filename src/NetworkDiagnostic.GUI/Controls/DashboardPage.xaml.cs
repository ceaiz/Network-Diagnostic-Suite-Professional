using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.Controls;

public partial class DashboardPage : UserControl
{
    private readonly DashboardViewModel _viewModel;
    private readonly DispatcherTimer _autoRefreshTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _subscribed;

    public DashboardPage()
    {
        InitializeComponent();
        LatencyChart.StateKey = "Dashboard.Latency"; // v2.9.0: survives navigation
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
        var snapshot = _viewModel.LatencySeries.Snapshot();
        var points = new List<TimePoint>(snapshot.Times.Length);
        for (var i = 0; i < snapshot.Times.Length; i++)
            points.Add(new TimePoint(snapshot.Times[i], snapshot.Values[i]));
        // v2.8.0 (item 15): the dashboard's latency chart uses the same
        // min/avg/max band as the Monitoring page (150 ms default warning
        // threshold line — the AppSettings default; the Monitoring page
        // reads the live setting).
        if (points.Count >= 2)
        {
            var band = ChartSeriesMath.BucketBand(
                [.. points.Select(p => new ChartPoint(p.Time, p.Value))], 60);
            LatencyChart.SetBand("Internet latency (ms)", "ms", band, threshold: 150);
        }
        else
        {
            LatencyChart.SetTimeSeries("Internet latency (ms)", "ms", [new TimeSeries("Latency", points)]);
        }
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
