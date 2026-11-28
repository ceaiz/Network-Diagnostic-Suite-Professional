using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Presentation;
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
        // v3.0.0: chart identities live in the XAML (StateKey on each
        // ChartPanelView) so kind + range survive navigation.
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
        // v2.9.0 (Part 0, item 2): the view model records samples without
        // dispatcher marshaling while this page is not visible.
        _viewModel.IsViewActive = true;
        ApplyPersistedChartKinds();
        ApplyLayoutSettings();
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
        _viewModel.IsViewActive = false;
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
        RefreshEventsSortIfNeeded();
        if (!_dirty) return;
        _dirty = false;
        RenderCharts();
    }

    // v2.6.0 (item 11): per-panel chart kinds persisted in
    // AppSettings.MonitoringChartKinds; Line stays the default.
    private (ChartPanelView Chart, string Key)[] Panels() =>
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

    // ── v2.9.0 (Part A): layout presets, sorting, persisted state ──────

    private bool _applyingLayout;

    /// <summary>Applies the persisted Part A layout state: chart size
    /// preset, overlay series order, both grids' sorts and the events
    /// list order. Runs on every load; guarded so applying state never
    /// re-persists it.</summary>
    private void ApplyLayoutSettings()
    {
        _applyingLayout = true;
        try
        {
            var current = App.GetService<ISettingsService>().Current;
            ApplyPreset(current.MonitoringChartPreset);
            _viewModel.OverlaySortMode = current.MonitoringOverlaySort;
            foreach (ComboBoxItem item in OverlaySortCombo.Items)
                if (string.Equals(item.Tag?.ToString(), current.MonitoringOverlaySort, StringComparison.OrdinalIgnoreCase))
                    OverlaySortCombo.SelectedItem = item;
            if (OverlaySortCombo.SelectedItem is null && OverlaySortCombo.Items.Count > 0)
                OverlaySortCombo.SelectedIndex = 0;
            ApplyGridSort(TargetsGrid, current.MonitoringTargetsSort);
            ApplyGridSort(AnomaliesGrid, current.MonitoringAnomaliesSort);
            EventsSortToggle.IsChecked = current.MonitoringEventsNewestFirst;
            ApplyEventsSort(current.MonitoringEventsNewestFirst);
        }
        catch (InvalidOperationException) { /* settings unavailable: defaults stand */ }
        finally { _applyingLayout = false; }
    }

    private static void SaveLayoutSetting(Action<AppSettings> mutate)
    {
        try
        {
            var settings = App.GetService<ISettingsService>();
            mutate(settings.Current);
            settings.Save(settings.Current);
        }
        catch (InvalidOperationException) { /* persistence is best-effort */ }
    }

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string preset }) return;
        ApplyPreset(preset);
        SaveLayoutSetting(s => s.MonitoringChartPreset = preset);
    }

    /// <summary>Chart panel size presets: the four chart rows share one
    /// minimum height per preset (the latency row keeps its larger
    /// weight). Rows remain splitter-resizable on top of the preset.</summary>
    private void ApplyPreset(string? preset)
    {
        var (minHeight, name) = preset switch
        {
            "Compact" => (150d, "Compact"),
            "Large" => (320d, "Large"),
            _ => (220d, "Comfortable")
        };
        LatencyRow.MinHeight = minHeight;
        ChartRow2.MinHeight = minHeight;
        ChartRow3.MinHeight = minHeight;
        ChartRow4.MinHeight = minHeight;
        foreach (var (button, tag) in new[]
        {
            (PresetCompactButton, "Compact"),
            (PresetComfortableButton, "Comfortable"),
            (PresetLargeButton, "Large")
        })
            button.FontWeight = tag == name ? FontWeights.Bold : FontWeights.Normal;
    }

    private void OnOverlaySortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingLayout) return;
        if (OverlaySortCombo.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        _viewModel.OverlaySortMode = mode;
        SaveLayoutSetting(s => s.MonitoringOverlaySort = mode);
        _dirty = true; // re-push the overlay with the new series order
    }

    /// <summary>Persists a grid's sort after the user clicks a header:
    /// the grid applies its own sorting first; the resulting view state
    /// is read back on the next dispatcher turn and saved.</summary>
    private void OnGridSorting(object sender, DataGridSortingEventArgs e)
    {
        if (_applyingLayout || sender is not System.Windows.Controls.DataGrid grid) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            var sort = view.SortDescriptions.FirstOrDefault();
            var saved = sort.PropertyName is null
                ? null
                : $"{sort.PropertyName}|{sort.Direction}";
            if (ReferenceEquals(grid, TargetsGrid))
                SaveLayoutSetting(s => s.MonitoringTargetsSort = saved);
            else
                SaveLayoutSetting(s => s.MonitoringAnomaliesSort = saved);
        });
    }

    private static void ApplyGridSort(System.Windows.Controls.DataGrid grid, string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return;
        var parts = saved.Split('|');
        if (parts.Length != 2 || !Enum.TryParse<ListSortDirection>(parts[1], out var direction)) return;
        var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(new SortDescription(parts[0], direction));
        foreach (var column in grid.Columns)
        {
            var member = column.SortMemberPath;
            if (string.IsNullOrEmpty(member) && column is DataGridBoundColumn bound
                && bound.Binding is System.Windows.Data.Binding binding)
                member = binding.Path.Path;
            column.SortDirection = string.Equals(member, parts[0], StringComparison.OrdinalIgnoreCase)
                ? direction
                : null;
        }
    }

    private void OnEventsSortChanged(object sender, RoutedEventArgs e)
    {
        var newestFirst = EventsSortToggle.IsChecked == true;
        ApplyEventsSort(newestFirst);
        if (_applyingLayout) return;
        SaveLayoutSetting(s => s.MonitoringEventsNewestFirst = newestFirst);
    }

    private bool _eventsNewestFirst = true;
    private int _eventsSortedCount = -1;

    private void ApplyEventsSort(bool newestFirst)
    {
        _eventsNewestFirst = newestFirst;
        var view = CollectionViewSource.GetDefaultView(EventsList.ItemsSource);
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(new SortDescription(
            nameof(EventRow.Time),
            newestFirst ? ListSortDirection.Descending : ListSortDirection.Ascending));
        _eventsSortedCount = _viewModel.Events.Count;
    }

    /// <summary>Keeps the events sort honest as new events arrive: the
    /// view sort applies to the items present when it was set, and the
    /// view model inserts new events at the head — which already IS the
    /// newest-first order, but for oldest-first the view is refreshed
    /// (re-sorted) whenever the count changed since the last refresh.
    /// Called from the page's refresh tick.</summary>
    private void RefreshEventsSortIfNeeded()
    {
        if (_eventsNewestFirst) return;
        if (_viewModel.Events.Count == _eventsSortedCount) return;
        _eventsSortedCount = _viewModel.Events.Count;
        CollectionViewSource.GetDefaultView(EventsList.ItemsSource).Refresh();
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
        // v3.0.0: every chart on this page is fed through the shared
        // ChartPanel model — the adapters below only translate VM data
        // into specs (stable ids, palette colours, Unix-second X).
        var vm = _viewModel;
        var latency = vm.LatencySeries.Snapshot();
        var lossSnapshot = vm.LossSeries.Snapshot();
        var threshold = LatencyWarningThreshold();
        var disconnects = ChartSeriesMath.ThresholdCrossings(
                ToCorePoints(lossSnapshot), 100)
            .Select(t => new NetworkDiagnostic.Core.Presentation.ChartMarker(t.ToUnixTimeSeconds(), "Disconnect"))
            .ToList();

        // Latency: min/avg/max band in the default Line kind (the
        // 2.8.0 behaviour), a plain line in user-selected kinds — the
        // threshold and disconnect markers ride along either way.
        LatencyChart.Title = "Internet latency (ms)";
        if (LatencyChart.CurrentKind == ChartKind.Line && latency.Times.Length >= 2)
        {
            var band = ChartSeriesMath.BucketBand(ToCorePoints(latency), 60);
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
            LatencyChart.Specs = [LineSpec("latency", "Latency", 0, latency)];
        }
        LatencyChart.Options = new ChartPanelOptions(
            NonNegativeY: true, Threshold: threshold,
            ThresholdTitle: threshold is { } t ? "Threshold " + t.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : null,
            Markers: disconnects);

        LossChart.Title = "Packet loss (%)";
        LossChart.Specs = [LineSpec("loss", "Loss", 1, lossSnapshot)];
        LossChart.Options = new ChartPanelOptions(NonNegativeY: true, FixedYMax: 100);

        JitterChart.Title = "Jitter (ms)";
        JitterChart.Specs = [LineSpec("jitter", "Jitter", 0, vm.JitterSeries.Snapshot())];
        JitterChart.Options = new ChartPanelOptions(NonNegativeY: true);

        DnsChart.Title = "DNS response (ms)";
        DnsChart.Specs = [LineSpec("dns", "DNS", 2, vm.DnsSeries.Snapshot())];
        DnsChart.Options = new ChartPanelOptions(NonNegativeY: true);

        HttpChart.Title = MonitoringViewModel.HttpSeriesLabel;
        HttpChart.Specs = [LineSpec("http", MonitoringViewModel.HttpSeriesLabel, 3, vm.HttpSeries.Snapshot())];
        HttpChart.Options = new ChartPanelOptions(NonNegativeY: true);

        // Gauge panel: current internet latency against a 500 ms scale,
        // drawn by the model-driven GaugePanelView.
        GaugeChart.Title = Services.LocalizationService.Get("Str.Monitoring.GaugeTitle", "Current latency (gauge)");
        GaugeChart.Label = "Latency";
        GaugeChart.Max = 500;
        GaugeChart.Value = latency.Values.Length > 0 ? latency.Values[^1] : 0;

        // Multi-target overlay: one spec per target history, threshold
        // + disconnect markers as before.
        MultiTargetChart.Title = Services.LocalizationService.Get(
            "Str.Monitoring.MultiTargetChartTitle", "Multi-target latency (ms)");
        var mtSpecs = new List<ChartSeriesSpec>();
        var history = vm.MultiTargetHistory;
        for (var i = 0; i < history.Count; i++)
        {
            var series = history[i];
            mtSpecs.Add(new ChartSeriesSpec(
                "mt-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                series.Label, ChartPalette.SeriesHexAt(i), ChartSeriesKind.Line,
                series.Points.Select(p => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                    p.Time.ToUnixTimeSeconds(), p.Value)).ToList()));
        }
        MultiTargetChart.Specs = mtSpecs;
        MultiTargetChart.Options = new ChartPanelOptions(
            NonNegativeY: true, Threshold: threshold,
            ThresholdTitle: threshold is { } mt ? "Threshold " + mt.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : null,
            Markers: vm.MultiTargetDisconnectMarkers
                .Select(m => new NetworkDiagnostic.Core.Presentation.ChartMarker(m.Time.ToUnixTimeSeconds(), m.Label))
                .ToList());
    }

    /// <summary>The configured latency warning threshold for the chart
    /// threshold lines; null when settings are unavailable (design time).</summary>
    private static double? LatencyWarningThreshold()
    {
        try { return App.GetService<ISettingsService>().Current.LatencyWarningMs; }
        catch (InvalidOperationException) { return null; }
    }

    private static List<NetworkDiagnostic.Core.Statistics.ChartPoint> ToCorePoints(
        (DateTimeOffset[] Times, double[] Values) snapshot)
    {
        var points = new List<NetworkDiagnostic.Core.Statistics.ChartPoint>(snapshot.Times.Length);
        for (var i = 0; i < snapshot.Times.Length; i++)
            points.Add(new NetworkDiagnostic.Core.Statistics.ChartPoint(snapshot.Times[i], snapshot.Values[i]));
        return points;
    }

    private static ChartSeriesSpec LineSpec(string id, string title, int colorIndex,
        (DateTimeOffset[] Times, double[] Values) snapshot) =>
        new(id, title, ChartPalette.SeriesHexAt(colorIndex), ChartSeriesKind.Line,
            ToCorePoints(snapshot).Select(p => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                p.Time.ToUnixTimeSeconds(), p.Value)).ToList());
}
