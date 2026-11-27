using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.Controls;

public partial class TrafficInspectorPage : UserControl
{
    private readonly TrafficInspectorViewModel _viewModel;
    private bool _subscribed;

    public TrafficInspectorPage()
    {
        InitializeComponent();
        // v2.9.0 (Part 0, item 3): stable chart identities (see
        // ChartViewStateStore) so kind + range survive navigation.
        ThroughputChart.StateKey = "Inspector.Throughput";
        ProcessChart.StateKey = "Inspector.Process";
        ProtocolChart.StateKey = "Inspector.Protocol";
        DestinationChart.StateKey = "Inspector.Destination";
        CountryChart.StateKey = "Inspector.Country";
        HeatmapChart.StateKey = "Inspector.Heatmap";
        _viewModel = App.GetService<TrafficInspectorViewModel>();
        DataContext = _viewModel;

        // The view model samples the aggregator on its own 1 s timer and bumps
        // ChartTick; the page only re-renders charts in response, following the
        // MonitoringPage loaded/unloaded subscription pattern (the view model
        // is a singleton, so the subscription must not leak).
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        // v2.6.0 keyboard shortcuts (also named in the button tooltips):
        // Ctrl+Space toggles the coherent pause, Ctrl+L clears the buffer.
        PreviewKeyDown += OnPreviewKeyDown;
        if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) return;
        if (e.Key == System.Windows.Input.Key.Space)
        {
            _viewModel.TogglePauseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.L)
        {
            _viewModel.ClearBufferCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        // v2.9.0 (Part 0, item 2): while this page is not the visible
        // section the view model skips its list/chart rebuilds entirely.
        _viewModel.IsViewActive = true;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        RenderCharts();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        _viewModel.IsViewActive = false;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrafficInspectorViewModel.ChartTick))
            RenderCharts();
    }

    private void RenderCharts()
    {
        var vm = _viewModel;
        var inPoints = new List<TimePoint>(vm.Throughput.Count);
        var outPoints = new List<TimePoint>(vm.Throughput.Count);
        foreach (var bucket in vm.Throughput)
        {
            inPoints.Add(new TimePoint(bucket.Timestamp, bucket.InBytes));
            outPoints.Add(new TimePoint(bucket.Timestamp, bucket.OutBytes));
        }
        ThroughputChart.SetTimeSeries(
            LocalizationService.Get("Str.Vm.Traffic.ThroughputTitle", "Throughput (bytes/s)"),
            LocalizationService.Get("Str.Vm.Traffic.UnitBytesPerSec", "bytes/s"),
            [
                new TimeSeries(LocalizationService.Get("Str.Vm.Traffic.InSeries", "Inbound"), inPoints),
                new TimeSeries(LocalizationService.Get("Str.Vm.Traffic.OutSeries", "Outbound"), outPoints)
            ]);
        ProcessChart.SetTimeSeries(
            LocalizationService.Get("Str.Vm.Traffic.ProcessTitle", "Per-process traffic (bytes/s)"),
            LocalizationService.Get("Str.Vm.Traffic.UnitBytesPerSec", "bytes/s"),
            vm.ProcessSeries);
        // v2.4.0: protocol share is a donut (ChartView.SetPie), per the brief;
        // the VM's ProtocolBars rows are (label, bytes) pairs either way.
        ProtocolChart.SetPie(
            LocalizationService.Get("Str.Vm.Traffic.ProtocolTitle", "Protocol share (bytes)"),
            vm.ProtocolBars);
        DestinationChart.SetBars(
            LocalizationService.Get("Str.Vm.Traffic.DestinationsTitle", "Top destinations (bytes)"),
            LocalizationService.Get("Str.Vm.Traffic.UnitBytes", "bytes"),
            vm.DestinationBars);
        // v2.8.0 (item 18): GeoIP destination map as a stylized country
        // bar-map — bytes per destination country, from the same DB-IP
        // lite aggregation as the enriched destination rows.
        CountryChart.SetBars(
            LocalizationService.Get("Str.Vm.Traffic.CountryTitle", "Traffic by destination country (bytes)"),
            LocalizationService.Get("Str.Vm.Traffic.UnitBytes", "bytes"),
            vm.CountryBars);
        // v2.8.0 (item 16): traffic heatmap — session throughput summed
        // into hour-of-day × day cells (shared ChartSeriesMath.Heatmap).
        var heatPoints = vm.ThroughputHistory
            .Select(b => new ChartPoint(b.Timestamp, b.InBytes + b.OutBytes))
            .ToList();
        var (heatValues, heatLabels) = ChartSeriesMath.Heatmap(heatPoints, days: 7);
        HeatmapChart.SetHeatmap(
            LocalizationService.Get("Str.Vm.Traffic.HeatmapTitle", "Traffic heatmap (bytes by hour of day)"),
            heatValues, heatLabels);
    }
}
