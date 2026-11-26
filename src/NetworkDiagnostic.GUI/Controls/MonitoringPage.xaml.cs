using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.Controls;

public partial class MonitoringPage : UserControl
{
    private readonly MonitoringViewModel _viewModel;
    private readonly DispatcherTimer _refreshTimer;
    private bool _dirty;
    private bool _subscribed;

    public MonitoringPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<MonitoringViewModel>();
        DataContext = _viewModel;

        // Samples arrive faster than we want to redraw. Mark dirty on every sample and
        // re-render at most twice per second from the dispatcher timer — real-time display
        // without the UI freezing on every event.
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };

        // Hooking our own Loaded/Unloaded cannot leak: the handlers live on this
        // instance, so nothing outside the page holds a reference to it through them.
        // The subscriptions that would leak are the ones to the singleton view model
        // and to the dispatcher timer, so those are attached in OnLoaded and detached
        // in OnUnloaded instead of in the constructor.
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        // A freshly constructed control is never loaded yet, so OnLoaded will run when
        // the page enters the visual tree. Guard the (re)used-instance case anyway.
        if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed) return;
        _subscribed = true;
        ApplyPersistedChartKinds();
        SubscribeChartKindChanges();
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _refreshTimer.Tick += OnRefreshTimerTick;
        ApplyRefreshInterval();
        SubscribeSettingsChanged();
        // Samples may have arrived while the page was not loaded; render them on the
        // first tick instead of waiting for the next sample.
        _dirty = true;
        _refreshTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        UnsubscribeChartKindChanges();
        UnsubscribeSettingsChanged();
        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnRefreshTimerTick;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _dirty = false;
    }

    // v2.7.0 (Phase 2): low-resource mode — the chart re-render timer runs
    // at 3× its normal 500 ms interval (1500 ms) via LowResourcePolicy.
    // Only the repaint cadence slows: samples keep arriving per engine
    // interval and the series buffers keep every sample, so the charts
    // show the same data, just refreshed less often. Applied on load and
    // live on settings save (SettingsChanged), unsubscribed on unload
    // alongside the page's other singleton subscriptions.
    private static readonly TimeSpan ChartRefreshNormal = TimeSpan.FromMilliseconds(500);

    private void ApplyRefreshInterval()
    {
        try
        {
            var lowResource = App.GetService<ISettingsService>().Current.LowResourceMode;
            _refreshTimer.Interval = LowResourcePolicy.ScaleRefreshInterval(ChartRefreshNormal, lowResource);
        }
        catch (InvalidOperationException) { /* settings unavailable: keep the normal interval */ }
    }

    private void OnSettingsChangedForRefreshRate(object? sender, AppSettings settings) => ApplyRefreshInterval();

    private void SubscribeSettingsChanged()
    {
        try { App.GetService<ISettingsService>().SettingsChanged += OnSettingsChangedForRefreshRate; }
        catch (InvalidOperationException) { /* settings unavailable at design time */ }
    }

    private void UnsubscribeSettingsChanged()
    {
        try { App.GetService<ISettingsService>().SettingsChanged -= OnSettingsChangedForRefreshRate; }
        catch (InvalidOperationException) { /* settings unavailable at design time */ }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) => _dirty = true;

    private void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        if (!_dirty) return;
        _dirty = false;
        RenderCharts();
    }

    // v2.6.0 (item 11): per-panel chart kinds persisted in
    // AppSettings.MonitoringChartKinds; Line stays the default.
    private (ChartView Chart, string Key)[] Panels() =>
        [(LatencyChart, "Latency"), (LossChart, "Loss"), (JitterChart, "Jitter"),
         (DnsChart, "Dns"), (HttpChart, "Http")];

    private void ApplyPersistedChartKinds()
    {
        try
        {
            var kinds = App.GetService<ISettingsService>().Current.MonitoringChartKinds;
            foreach (var (chart, key) in Panels())
                if (kinds is not null && kinds.TryGetValue(key, out var name)
                    && Enum.TryParse<ChartKind>(name, out var kind))
                    chart.SetKind(kind);
        }
        catch (InvalidOperationException) { /* settings unavailable: keep Line default */ }
    }

    private void SubscribeChartKindChanges()
    {
        foreach (var (chart, _) in Panels()) chart.KindChanged += OnChartKindChanged;
    }

    private void UnsubscribeChartKindChanges()
    {
        foreach (var (chart, _) in Panels()) chart.KindChanged -= OnChartKindChanged;
    }

    private void OnChartKindChanged(object? sender, ChartKind kind)
    {
        try
        {
            var settings = App.GetService<ISettingsService>();
            var current = settings.Current;
            current.MonitoringChartKinds ??= [];
            foreach (var (chart, key) in Panels())
                if (ReferenceEquals(chart, sender))
                    current.MonitoringChartKinds[key] = kind.ToString();
            settings.Save(current);
        }
        catch (InvalidOperationException) { /* persistence is best-effort */ }
    }

    private void RenderCharts()
    {
        var vm = _viewModel;
        var latency = vm.LatencySeries.Snapshot();
        var latencyPoints = ToPoints(latency);
        var lossSnapshot = vm.LossSeries.Snapshot();
        var lossPoints = ToPoints(lossSnapshot);
        // v2.8.0 (items 14/15): the latency chart carries the configured
        // warning threshold as a dashed line, disconnect markers where
        // packet loss hit 100%, and — in its default Line kind — renders
        // as the min/avg/max BAND instead of a single bare line. Other
        // user-selected kinds keep the (now smoothed + gradient-filled)
        // series rendering, with the same threshold and markers.
        var threshold = LatencyWarningThreshold();
        var disconnects = ChartSeriesMath.ThresholdCrossings(
                [.. lossPoints.Select(p => new ChartPoint(p.Time, p.Value))], 100)
            .Select(t => new ChartEventMarker(t, "Disconnect"))
            .ToList();
        if (LatencyChart.CurrentKind == ChartKind.Line && latencyPoints.Count >= 2)
        {
            var band = ChartSeriesMath.BucketBand(
                [.. latencyPoints.Select(p => new ChartPoint(p.Time, p.Value))], 60);
            LatencyChart.SetBand("Internet latency (ms)", "ms", band, threshold, disconnects);
        }
        else
        {
            LatencyChart.SetTimeSeries("Internet latency (ms)", "ms",
                [new TimeSeries("Latency", latencyPoints)], threshold: threshold, markers: disconnects);
        }
        LossChart.SetTimeSeries("Packet loss (%)", "%",
            [new TimeSeries("Loss", lossPoints)], 0, 100);
        var jitter = vm.JitterSeries.Snapshot();
        JitterChart.SetTimeSeries("Jitter (ms)", "ms",
            [new TimeSeries("Jitter", ToPoints(jitter))]);
        var dns = vm.DnsSeries.Snapshot();
        DnsChart.SetTimeSeries("DNS response (ms)", "ms",
            [new TimeSeries("DNS", ToPoints(dns))]);
        var http = vm.HttpSeries.Snapshot();
        HttpChart.SetTimeSeries(MonitoringViewModel.HttpSeriesLabel, "ms",
            [new TimeSeries(MonitoringViewModel.HttpSeriesLabel, ToPoints(http))]);
        // Gauge panel: current internet latency against a 500 ms scale
        // (v2.8.0: rendered as the arc gauge with zones).
        var latestLatency = latency.Values.Length > 0 ? latency.Values[^1] : 0;
        GaugeChart.SetGauge(
            Services.LocalizationService.Get("Str.Monitoring.GaugeTitle", "Current latency (gauge)"),
            "Latency", latestLatency, 500);
        // v2.8.0 (item 17): combined multi-target overlay — persisted
        // per-target latency history (seeded by the view model from the
        // sample store) plus live points, threshold + disconnect markers.
        MultiTargetChart.SetTimeSeries(
            Services.LocalizationService.Get("Str.Monitoring.MultiTargetChartTitle", "Multi-target latency (ms)"),
            "ms", vm.MultiTargetHistory,
            threshold: threshold, markers: vm.MultiTargetDisconnectMarkers);
    }

    /// <summary>The configured latency warning threshold for the chart
    /// threshold lines; null when settings are unavailable (design time).</summary>
    private static double? LatencyWarningThreshold()
    {
        try { return App.GetService<ISettingsService>().Current.LatencyWarningMs; }
        catch (InvalidOperationException) { return null; }
    }

    private static List<TimePoint> ToPoints((DateTimeOffset[] Times, double[] Values) snapshot)
    {
        var points = new List<TimePoint>(snapshot.Times.Length);
        for (var i = 0; i < snapshot.Times.Length; i++)
            points.Add(new TimePoint(snapshot.Times[i], snapshot.Values[i]));
        return points;
    }
}
