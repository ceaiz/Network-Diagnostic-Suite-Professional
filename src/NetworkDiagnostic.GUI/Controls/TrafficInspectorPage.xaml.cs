using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Controls;

public partial class TrafficInspectorPage : UserControl
{
    private readonly TrafficInspectorViewModel _viewModel;
    private bool _subscribed;

    public TrafficInspectorPage()
    {
        InitializeComponent();
        // v3.0.0: the time charts carry their StateKey in XAML; the
        // donut / category / heatmap panels have no kind to persist.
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
        // v3.0.0: all six analytics charts are fed through the shared
        // ChartPanel family — adapters only translate VM data to specs.
        var vm = _viewModel;
        var bytesUnit = LocalizationService.Get("Str.Vm.Traffic.UnitBytesPerSec", "bytes/s");

        ThroughputChart.Title = LocalizationService.Get("Str.Vm.Traffic.ThroughputTitle", "Throughput (bytes/s)");
        ThroughputChart.YAxisLabel = bytesUnit;
        ThroughputChart.Specs =
        [
            new ChartSeriesSpec("inbound",
                LocalizationService.Get("Str.Vm.Traffic.InSeries", "Inbound"),
                ChartPalette.SeriesHexAt(0), ChartSeriesKind.Line,
                vm.Throughput.Select(b => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                    b.Timestamp.ToUnixTimeSeconds(), b.InBytes)).ToList()),
            new ChartSeriesSpec("outbound",
                LocalizationService.Get("Str.Vm.Traffic.OutSeries", "Outbound"),
                ChartPalette.SeriesHexAt(1), ChartSeriesKind.Line,
                vm.Throughput.Select(b => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                    b.Timestamp.ToUnixTimeSeconds(), b.OutBytes)).ToList()),
        ];
        ThroughputChart.Options = new ChartPanelOptions(NonNegativeY: true);

        ProcessChart.Title = LocalizationService.Get("Str.Vm.Traffic.ProcessTitle", "Per-process traffic (bytes/s)");
        ProcessChart.YAxisLabel = bytesUnit;
        var processSpecs = new List<ChartSeriesSpec>();
        for (var i = 0; i < vm.ProcessSeries.Count; i++)
        {
            var series = vm.ProcessSeries[i];
            processSpecs.Add(new ChartSeriesSpec(
                "proc-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                series.Label, ChartPalette.SeriesHexAt(i), ChartSeriesKind.Line,
                series.Points.Select(p => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                    p.Time.ToUnixTimeSeconds(), p.Value)).ToList()));
        }
        ProcessChart.Specs = processSpecs;
        ProcessChart.Options = new ChartPanelOptions(NonNegativeY: true);

        // Protocol share: the model-driven donut (labels cannot collide).
        ProtocolChart.Title = LocalizationService.Get("Str.Vm.Traffic.ProtocolTitle", "Protocol share (bytes)");
        ProtocolChart.Slices = vm.ProtocolBars
            .Select((bar, i) => new DonutSliceSpec(bar.Label, bar.Value, ChartPalette.SeriesHexAt(i)))
            .ToList();

        // Top destinations / countries: category bars on the shared
        // model (X = category index; the view's axis plan keeps the
        // labels readable — §2.3D).
        DestinationChart.Title = LocalizationService.Get("Str.Vm.Traffic.DestinationsTitle", "Top destinations (bytes)");
        DestinationChart.YAxisLabel = LocalizationService.Get("Str.Vm.Traffic.UnitBytes", "bytes");
        DestinationChart.Specs = [CategorySpec("destinations", vm.DestinationBars)];
        DestinationChart.Options = new ChartPanelOptions(
            NonNegativeY: true, Categories: vm.DestinationBars.Select(b => b.Label).ToList());

        CountryChart.Title = LocalizationService.Get("Str.Vm.Traffic.CountryTitle", "Traffic by destination country (bytes)");
        CountryChart.YAxisLabel = LocalizationService.Get("Str.Vm.Traffic.UnitBytes", "bytes");
        CountryChart.Specs = [CategorySpec("countries", vm.CountryBars)];
        CountryChart.Options = new ChartPanelOptions(
            NonNegativeY: true, Categories: vm.CountryBars.Select(b => b.Label).ToList());

        // Traffic heatmap — session throughput summed into hour-of-day
        // × day cells (shared ChartSeriesMath.Heatmap, unchanged).
        var heatPoints = vm.ThroughputHistory
            .Select(b => new NetworkDiagnostic.Core.Statistics.ChartPoint(b.Timestamp, b.InBytes + b.OutBytes))
            .ToList();
        var (heatValues, heatLabels) = ChartSeriesMath.Heatmap(heatPoints, days: 7);
        HeatmapChart.Title = LocalizationService.Get("Str.Vm.Traffic.HeatmapTitle", "Traffic heatmap (bytes by hour of day)");
        HeatmapChart.Values = heatValues;
        HeatmapChart.RowLabels = heatLabels;
        return;

        static ChartSeriesSpec CategorySpec(string id, IReadOnlyList<(string Label, double Value)> bars) =>
            new(id, id, ChartPalette.SeriesHexAt(0), ChartSeriesKind.Line,
                bars.Select((bar, i) => new NetworkDiagnostic.Core.Presentation.ChartPoint(i, bar.Value)).ToList());
    }
}
