using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Core.Statistics;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// v3.0.0: THE desktop chart panel — the only line/area/bar/step/gauge
/// chart host in the app (the legacy ChartView is retired). It is
/// driven end-to-end by the shared <see cref="ChartPanelModel"/>:
///
///  • Pages hand it series SPECS; the view windows them by the
///    selected range (anchored to the data, never the wall clock),
///    builds the model, and draws exactly the model's final points.
///  • The legend is built from the model's legend list — one chip per
///    series. No plottable ever receives a LegendText and ScottPlot's
///    auto legend stays hidden: the 2.9.2 duplicate-legend defect
///    class (per-segment labels, 2–5 entries per series) cannot recur.
///  • Axis limits are the model's ranges and every model point is
///    already clamped into them, so no stroke can leave the plot.
///  • Kind (Line/Area/Bar/Step/Gauge) and range persist per
///    <see cref="StateKey"/> via ChartViewStateStore, as before.
/// </summary>
public partial class ChartPanelView : UserControl
{
    // v3.0.1 (#2): the default window is the last hour, not All. The
    // multi-target history is seeded with 24 h of persisted samples;
    // opening on All compressed the live session into a few pixels at
    // the right edge (the owner's "two clusters" smoke finding). All
    // remains one click away; a stored per-chart state still wins.
    private ChartRange _range = ChartRange.OneHour;
    private ChartKind _kind = ChartKind.Line;
    private ChartPanelModel? _model;
    private bool _restoring;

    public ChartPanelView()
    {
        InitializeComponent();
        Plot.Plot.HideLegend();
        Plot.MouseMove += OnMouseMove;
        Plot.MouseLeave += (_, _) => CursorText.Text = string.Empty;
        SubscribeTheme();
        Unloaded += (_, _) => { UnsubscribeTheme(); SaveState(); };
        Loaded += (_, _) => { SubscribeTheme(); RestoreState(); Rebuild(); };
        SizeChanged += (_, _) => { if (_model?.Categories is not null) Render(); };
    }

    // v3.0.0 (§3.1 audit): the theme subscription must be symmetric —
    // a view that is unloaded and later re-loaded (cached page
    // navigation) must follow theme changes again. Subscribe in the
    // ctor AND on every Loaded, unsubscribe on Unloaded, guarded so
    // it is never doubled.
    private bool _themeSubscribed;

    private void SubscribeTheme()
    {
        if (_themeSubscribed) return;
        PlotTheme.ThemeChanged += OnThemeChanged;
        _themeSubscribed = true;
    }

    private void UnsubscribeTheme()
    {
        if (!_themeSubscribed) return;
        PlotTheme.ThemeChanged -= OnThemeChanged;
        _themeSubscribed = false;
    }

    private void OnThemeChanged(object? sender, string theme) => Render();

    // ── Inputs ──────────────────────────────────────────────────────

    public static readonly DependencyProperty SpecsProperty = DependencyProperty.Register(
        nameof(Specs), typeof(IReadOnlyList<ChartSeriesSpec>), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, _) => ((ChartPanelView)d).Rebuild()));

    /// <summary>The series to chart (page adapters convert VM data into specs).</summary>
    public IReadOnlyList<ChartSeriesSpec>? Specs
    {
        get => (IReadOnlyList<ChartSeriesSpec>?)GetValue(SpecsProperty);
        set => SetValue(SpecsProperty, value);
    }

    public static readonly DependencyProperty OptionsProperty = DependencyProperty.Register(
        nameof(Options), typeof(ChartPanelOptions), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, _) => ((ChartPanelView)d).Rebuild()));

    /// <summary>Model build options (non-negative axis, threshold, markers, categories…).</summary>
    public ChartPanelOptions? Options
    {
        get => (ChartPanelOptions?)GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, e) => ((ChartPanelView)d).TitleText.Text = (string?)e.NewValue ?? string.Empty));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty YAxisLabelProperty = DependencyProperty.Register(
        nameof(YAxisLabel), typeof(string), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, _) => ((ChartPanelView)d).Render()));

    /// <summary>Label for the value axis (e.g. "ms", "Mbps").</summary>
    public string? YAxisLabel
    {
        get => (string?)GetValue(YAxisLabelProperty);
        set => SetValue(YAxisLabelProperty, value);
    }

    public static readonly DependencyProperty EmptyMessageProperty = DependencyProperty.Register(
        nameof(EmptyMessage), typeof(string), typeof(ChartPanelView),
        new PropertyMetadata("No data to display yet.", (d, _) => ((ChartPanelView)d).Render()));

    public string? EmptyMessage
    {
        get => (string?)GetValue(EmptyMessageProperty);
        set => SetValue(EmptyMessageProperty, value);
    }

    public static readonly DependencyProperty TimeAxisProperty = DependencyProperty.Register(
        nameof(TimeAxis), typeof(bool), typeof(ChartPanelView),
        new PropertyMetadata(false, (d, _) => ((ChartPanelView)d).Rebuild()));

    /// <summary>True when the specs' X values are Unix seconds (date/time axis + range selector).</summary>
    public bool TimeAxis
    {
        get => (bool)GetValue(TimeAxisProperty);
        set => SetValue(TimeAxisProperty, value);
    }

    public static readonly DependencyProperty StateKeyProperty = DependencyProperty.Register(
        nameof(StateKey), typeof(string), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, _) => ((ChartPanelView)d).RestoreState()));

    /// <summary>Stable identity for kind/range persistence across navigation.</summary>
    public string? StateKey
    {
        get => (string?)GetValue(StateKeyProperty);
        set => SetValue(StateKeyProperty, value);
    }

    /// <summary>The currently selected chart kind (persisted via <see cref="StateKey"/>).</summary>
    public ChartKind CurrentKind => _kind;

    /// <summary>The current persisted view state (kind + range).</summary>
    public ChartViewState CurrentState => new(_kind, _range);

    /// <summary>How many times this panel has rendered (performance-budget tests).</summary>
    public int RenderCount { get; private set; }

    /// <summary>Total time spent rendering on this panel (performance-budget tests).</summary>
    public TimeSpan TotalRenderDuration { get; private set; }

    /// <summary>Duration of the most recent render (performance-budget tests).</summary>
    public TimeSpan LastRenderDuration { get; private set; }

    /// <summary>Raised after a successful PNG/SVG export, with the file path.</summary>
    public event EventHandler<string>? Exported;

    /// <summary>Raised when the user changes the chart kind (pages persist it).</summary>
    public event EventHandler<ChartKind>? KindChanged;

    /// <summary>Sets the chart kind programmatically (persisted-state restore; does not raise <see cref="KindChanged"/>).</summary>
    public void SetKind(ChartKind kind)
    {
        _kind = kind;
        _restoring = true;
        SyncToolbar();
        _restoring = false;
        SaveState();
        Rebuild();
    }

    /// <summary>Sets the time range programmatically (persisted-state restore).</summary>
    public void SetRange(ChartRange range)
    {
        _range = range;
        SyncToolbar();
        SaveState();
        Rebuild();
    }

    /// <summary>
    /// Chart failure sink, wired once by the app shell to the
    /// Diagnostics Log ("Charts" category) — the same error path the
    /// legacy ChartView used. Static because pages construct chart
    /// panels in XAML, outside DI.
    /// </summary>
    public static Action<string>? DiagnosticsSink { get; set; }

    // ── State persistence ───────────────────────────────────────────

    private void RestoreState()
    {
        if (StateKey is not { } key || !ChartViewStateStore.TryGet(key, out var state) || state is null) return;
        _restoring = true;
        _kind = state.Kind;
        _range = state.Range;
        SyncToolbar();
        _restoring = false;
    }

    private void SaveState()
    {
        if (StateKey is { } key)
            ChartViewStateStore.Save(key, new ChartViewState(_kind, _range));
    }

    private void SyncToolbar()
    {
        foreach (var obj in KindCombo.Items)
            if (obj is ComboBoxItem item && item.Tag?.ToString() == _kind.ToString())
                KindCombo.SelectedItem = item;
        // v3.0.1 (Tier 2): the active range is unmistakable — accent
        // fill via the active style, not just a bold glyph.
        var active = (Style)FindResource("ChartToolButtonActive");
        var normal = (Style)FindResource("ChartToolButton");
        foreach (var child in RangePanel.Children)
            if (child is Button b)
                b.Style = b.Tag?.ToString() == _range.ToString() ? active : normal;
    }

    // ── Model building (range windowing anchored to the data) ──────

    private void Rebuild()
    {
        try
        {
            RebuildCore();
        }
        catch (Exception ex)
        {
            // Route through the app's chart error path (Diagnostics Log)
            // instead of escaping to the global "Unexpected error"
            // popup; the panel falls back to its empty state.
            try { DiagnosticsSink?.Invoke("ChartPanel build failed: " + ex.Message); }
            catch (Exception) { /* diagnostics must never break a chart */ }
            _model = null;
            Render();
        }
    }

    private void RebuildCore()
    {
        var specs = Specs;
        if (specs is null) { _model = null; Render(); return; }

        var windowed = WindowSpecs(specs, _range);
        // Kind override: Area turns Line specs into Area specs; Band and
        // category specs keep their identity and lock the kind control.
        if (_kind == ChartKind.Area)
            windowed = windowed.Select(s => s.Kind == ChartSeriesKind.Line
                ? s with { Kind = ChartSeriesKind.Area } : s).ToList();
        else if (_kind == ChartKind.Line)
            windowed = windowed.Select(s => s.Kind == ChartSeriesKind.Area
                ? s with { Kind = ChartSeriesKind.Line } : s).ToList();

        _model = ChartPanelModel.Build(windowed, Options);
        Render();
    }

    private IReadOnlyList<ChartSeriesSpec> WindowSpecs(IReadOnlyList<ChartSeriesSpec> specs, ChartRange range)
    {
        if (range == ChartRange.All || !TimeAxis) return specs;
        var window = range switch
        {
            ChartRange.OneMinute => 60.0,
            ChartRange.FiveMinutes => 300.0,
            ChartRange.OneHour => 3600.0,
            ChartRange.TwentyFourHours => 86400.0,
            _ => double.PositiveInfinity,
        };
        var anchor = double.NegativeInfinity;
        foreach (var s in specs)
            foreach (var p in s.Points)
                if (p.Y is not null && p.X > anchor) anchor = p.X;
        if (double.IsNegativeInfinity(anchor)) return specs;
        var from = anchor - window;
        return specs.Select(s => s with
        {
            Points = s.Points.Where(p => p.X >= from).ToList(),
            BandMin = s.BandMin?.Where(p => p.X >= from).ToList(),
            BandMax = s.BandMax?.Where(p => p.X >= from).ToList(),
        }).ToList();
    }

    // ── Rendering ───────────────────────────────────────────────────

    private void Render()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            RenderCore();
        }
        finally
        {
            started.Stop();
            RenderCount++;
            LastRenderDuration = started.Elapsed;
            TotalRenderDuration += started.Elapsed;
        }
    }

    private void RenderCore()
    {
        var plot = Plot.Plot;
        plot.Clear();
        LegendPanel.Children.Clear();

        var model = _model;
        var isGauge = _kind == ChartKind.Gauge && model is not null && model.Categories is null;
        Plot.Visibility = isGauge ? Visibility.Collapsed : Visibility.Visible;
        GaugeHost.Visibility = isGauge ? Visibility.Visible : Visibility.Collapsed;

        var empty = model is null || model.IsEmpty;
        EmptyText.Visibility = empty && !isGauge ? Visibility.Visible : Visibility.Collapsed;
        if (empty) EmptyText.Text = EmptyMessage ?? string.Empty;

        // Toolbar availability follows the data shape (as the legacy view did).
        var categorical = model?.Categories is not null;
        var hasBand = model?.Series.Any(s => s.Kind == ChartSeriesKind.Band) == true;
        RangePanel.Visibility = TimeAxis && !categorical ? Visibility.Visible : Visibility.Collapsed;
        KindCombo.IsEnabled = !categorical && !hasBand;
        KindLabel.Visibility = KindCombo.Visibility;
        if (model is null) { Plot.Refresh(); return; }

        PlotTheme.Style(plot);
        BuildLegend(model);

        if (isGauge)
        {
            var first = model.Series.Count > 0 ? model.Series[0] : null;
            // v3.0.1 (#5): the gauge shows the latest COMPLETED raw
            // measurement — in 3.0.0 it read the smoothed emission's
            // final point, which for the throughput series is the
            // aggregator's in-progress second bucket (0 at tick phase),
            // so the gauge sat at 0.0 during live traffic.
            GaugeHost.Value = first is null
                ? 0
                : ChartPanelModel.LatestValue(first, TimeAxis, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ?? 0;
            GaugeHost.Min = 0;
            GaugeHost.Max = Options?.FixedYMax ?? Math.Max(model.YMax, 1);
            GaugeHost.Label = first?.Title;
            return;
        }
        if (model.IsEmpty) { Plot.Refresh(); return; }

        double MapX(double x) => TimeAxis && model.Categories is null
            ? DateTimeOffset.FromUnixTimeSeconds((long)x).LocalDateTime.ToOADate()
            : x;

        // Category charts are always bars (their kind control is locked).
        var barMode = _kind == ChartKind.Bar || model.Categories is not null;
        foreach (var series in model.Series)
        {
            var color = ScottPlot.Color.FromHex(series.ColorHex);
            if (barMode)
            {
                // v3.0.1 (#6): bars are drawn from the RAW points, one
                // bar per real measurement, width from the raw spacing.
                // The 3.0.0 code bar-rendered the SMOOTHED emission:
                // hundreds of spline samples became hairline bars, and
                // a singleton segment fell back to a width of 1.0 axis
                // units — a full DAY on a time axis — painting a giant
                // rectangle over the chart.
                var diffs = new List<double>();
                foreach (var seg in series.RawSegments)
                    for (var i = 1; i < seg.Points.Count; i++)
                    {
                        var d = MapX(seg.Points[i].X) - MapX(seg.Points[i - 1].X);
                        if (d > 0) diffs.Add(d);
                    }
                double barWidth;
                if (diffs.Count > 0)
                {
                    diffs.Sort();
                    barWidth = Math.Max(diffs[diffs.Count / 2] * 0.7, 1e-6);
                }
                else
                {
                    var span = MapX(model.XMax) - MapX(model.XMin);
                    var count = Math.Max(1, series.RawSegments.Sum(s => s.Points.Count));
                    barWidth = Math.Max(span / count * 0.7, 1e-6);
                }
                foreach (var segment in series.RawSegments)
                {
                    if (segment.Points.Count == 0) continue;
                    var bars = plot.Add.Bars(
                        segment.Points.Select(p => MapX(p.X)).ToArray(),
                        segment.Points.Select(p => p.Y).ToArray());
                    for (var b = 0; b < bars.Bars.Count; b++)
                    {
                        bars.Bars[b].Size = barWidth;
                        bars.Bars[b].FillColor = color.WithOpacity(0.85);
                    }
                }
                continue;
            }
            // v3.0.1 (#6): Step also renders the RAW points (a step of
            // spline samples is meaningless); Line/Area/Band keep the
            // model's smoothed emission.
            var renderSegments = _kind == ChartKind.StepLine && series.Kind != ChartSeriesKind.Band
                ? series.RawSegments
                : series.Segments;
            foreach (var segment in renderSegments)
            {
                if (segment.Points.Count == 0) continue;
                var xs = segment.Points.Select(p => MapX(p.X)).ToArray();
                var ys = segment.Points.Select(p => p.Y).ToArray();

                if (series.Kind == ChartSeriesKind.Band && segment.BandMinPoints is { Count: > 0 } bMin
                    && segment.BandMaxPoints is { Count: > 0 } bMax)
                {
                    var maxScatter = plot.Add.Scatter(bMax.Select(p => MapX(p.X)).ToArray(), bMax.Select(p => p.Y).ToArray());
                    var minScatter = plot.Add.Scatter(bMin.Select(p => MapX(p.X)).ToArray(), bMin.Select(p => p.Y).ToArray());
                    maxScatter.LineWidth = 0; maxScatter.MarkerSize = 0;
                    minScatter.LineWidth = 0; minScatter.MarkerSize = 0;
                    var fill = plot.Add.FillY(maxScatter, minScatter);
                    fill.FillStyle.Color = color.WithAlpha(0.22);
                }
                else
                {
                    if (series.Kind == ChartSeriesKind.Area)
                    {
                        var zeros = xs.Select(_ => model.YMin).ToArray();
                        var area = plot.Add.FillY(xs, ys, zeros);
                        area.FillStyle.Color = color.WithAlpha(0.28);
                        area.LineWidth = 0;
                    }
                    var line = plot.Add.Scatter(_kind == ChartKind.StepLine ? StepTransform(xs, ys) : xs,
                        _kind == ChartKind.StepLine ? StepTransformYs(xs, ys) : ys);
                    line.Color = color;
                    line.LineWidth = 2;
                    line.MarkerSize = segment.Points.Count > 200 ? 0 : 3.5f;
                    // NO LegendText — ever. The legend lives in the header.
                }
            }
        }

        if (model.Threshold is { } threshold)
        {
            var line = plot.Add.HorizontalLine(threshold);
            line.Color = ScottPlot.Color.FromHex("#D95757");
            line.LinePattern = LinePattern.Dashed;
            line.LineWidth = 1.5f;
        }
        foreach (var marker in model.Markers)
        {
            var v = plot.Add.VerticalLine(MapX(marker.X));
            v.Color = ScottPlot.Color.FromHex(ChartPalette.MutedDarkHex);
            v.LinePattern = LinePattern.Dashed;
            v.LineWidth = 1;
        }

        // v3.0.1 (#2): install the DATE axis before limits are set —
        // 3.0.0 never did, so the bottom axis stayed numeric and every
        // tick label rendered the raw OADate number ("46,355").
        if (TimeAxis && model.Categories is null)
            plot.Axes.DateTimeTicksBottom();
        ApplyLimits(plot, model);
        if (YAxisLabel is { } yLabel) plot.Axes.Left.Label.Text = yLabel;
        if (model.Categories is { } categories) ApplyCategoryAxis(plot, categories);
        else if (TimeAxis) ApplyTimeAxis(plot, model);
        Plot.Refresh();
    }

    /// <summary>Axis limits from the model. Category axes are padded by
    /// half a slot on both sides (v3.0.1 #3): with limits exactly
    /// [0, n−1] the first/last bars sit ON the frame edge and their
    /// labels are clipped by it (the owner's United States / Poland
    /// finding).</summary>
    private void ApplyLimits(ScottPlot.Plot plot, ChartPanelModel model)
    {
        if (model.Categories is not null)
            plot.Axes.SetLimitsX(model.XMin - 0.5, model.XMax + 0.5);
        else if (TimeAxis)
            plot.Axes.SetLimitsX(
                DateTimeOffset.FromUnixTimeSeconds((long)model.XMin).LocalDateTime.ToOADate(),
                DateTimeOffset.FromUnixTimeSeconds((long)model.XMax).LocalDateTime.ToOADate());
        else
            plot.Axes.SetLimitsX(model.XMin, model.XMax);
        plot.Axes.SetLimitsY(model.YMin, model.YMax);
    }

    private void BuildLegend(ChartPanelModel model)
    {
        foreach (var entry in model.Legend)
        {
            var chip = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
            if (entry.IsThreshold)
            {
                chip.Children.Add(new Rectangle
                {
                    Width = 14, Height = 2, VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Fill = new SolidColorBrush(ParseColor(entry.ColorHex)),
                });
            }
            else
            {
                chip.Children.Add(new Rectangle
                {
                    Width = 14, Height = 3, VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Fill = new SolidColorBrush(ParseColor(entry.ColorHex)),
                });
            }
            chip.Children.Add(new TextBlock
            {
                Text = entry.Title, FontSize = 11.5, Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
            });
            LegendPanel.Children.Add(chip);
        }
    }

    private void ApplyCategoryAxis(ScottPlot.Plot plot, IReadOnlyList<string> categories)
    {
        // Only the plan's visible indices become ticks — the rest are
        // elided by construction (§2.3D) and stay reachable via the
        // cursor readout, which resolves every category index.
        var plan = AxisLabelLayout.Plan(categories, Math.Max(60, ActualWidth - 70), 7);
        plot.Axes.Bottom.SetTicks(
            plan.VisibleIndices.Select(i => (double)i).ToArray(),
            plan.VisibleIndices.Select(i => categories[i]).ToArray());
        plot.Axes.Bottom.TickLabelStyle.Rotation = plan.Rotate ? -35 : 0;
    }

    private static void ApplyTimeAxis(ScottPlot.Plot plot, ChartPanelModel model)
    {
        var from = DateTimeOffset.FromUnixTimeSeconds((long)model.XMin).LocalDateTime;
        var to = DateTimeOffset.FromUnixTimeSeconds((long)model.XMax).LocalDateTime;
        // v3.0.1 (#2): the formatter covers BOTH spans now — same-day
        // charts get HH:mm ticks, multi-day charts (seeded history)
        // get day+time ticks so adjacent labels can never collapse
        // into one repeated string.
        if (plot.Axes.Bottom.TickGenerator is ScottPlot.TickGenerators.DateTimeAutomatic automatic)
        {
            automatic.LabelFormatter = from.Date == to.Date
                ? dt => dt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                : dt => dt.ToString("dd MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }
        plot.Axes.Bottom.Label.Text = from.Date == to.Date
            ? from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
              + " → " + to.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Step interpolation: hold each value until the next X (line points).</summary>
    private static double[] StepTransform(double[] xs, double[] ys)
    {
        if (xs.Length < 2) return xs;
        var outp = new List<double>(xs.Length * 2 - 1) { xs[0] };
        for (var i = 1; i < xs.Length; i++) { outp.Add(xs[i]); outp.Add(xs[i]); }
        return outp.ToArray();
    }

    private static double[] StepTransformYs(double[] xs, double[] ys)
    {
        if (ys.Length < 2) return ys;
        var outp = new List<double>(ys.Length * 2 - 1) { ys[0] };
        for (var i = 1; i < ys.Length; i++) { outp.Add(ys[i - 1]); outp.Add(ys[i]); }
        return outp.ToArray();
    }

    // ── Toolbar ─────────────────────────────────────────────────────

    private void RangeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && Enum.TryParse<ChartRange>(b.Tag?.ToString(), out var range))
        {
            _range = range;
            SyncToolbar();
            SaveState();
            Rebuild();
        }
    }

    private void KindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoring) return;
        if (KindCombo.SelectedItem is ComboBoxItem item
            && Enum.TryParse<ChartKind>(item.Tag?.ToString(), out var kind))
        {
            _kind = kind;
            SaveState();
            KindChanged?.Invoke(this, kind);
            Rebuild();
        }
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e)
    {
        if (_model is { } model)
        {
            ApplyLimits(Plot.Plot, model);
            Plot.Refresh();
        }
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = SuggestedName("png") };
        if (dialog.ShowDialog() != true) return;
        try { Plot.Plot.SavePng(dialog.FileName, 1200, 700); NotifyExport(dialog.FileName); }
        catch (Exception ex) { ShowExportError("Chart export", ex); }
    }

    private void ExportSvg_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "SVG vector|*.svg", FileName = SuggestedName("svg") };
        if (dialog.ShowDialog() != true) return;
        try { Plot.Plot.SaveSvg(dialog.FileName, 1200, 700); NotifyExport(dialog.FileName); }
        catch (Exception ex) { ShowExportError("SVG export", ex); }
    }

    private void NotifyExport(string path)
    {
        CursorText.Text = "Saved: " + System.IO.Path.GetFileName(path);
        Exported?.Invoke(this, path);
    }

    private static void ShowExportError(string what, Exception ex)
        => MessageBox.Show($"{what} failed: {ex.Message}", "Export error", MessageBoxButton.OK, MessageBoxImage.Warning);

    private string SuggestedName(string extension)
        => $"{(string.IsNullOrWhiteSpace(Title) ? "chart" : Title!.Replace(' ', '-').Replace('/', '-'))}.{extension}";

    // ── Cursor readout ──────────────────────────────────────────────

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        try
        {
            if (_model is not { } model || model.IsEmpty || _kind == ChartKind.Gauge) return;
            var pos = e.GetPosition(Plot);
            var coords = Plot.Plot.GetCoordinates(new Pixel(pos.X, pos.Y));
            var dataX = TimeAxis && model.Categories is null
                ? new DateTimeOffset(DateTime.FromOADate(coords.X)).ToUnixTimeSeconds()
                : coords.X;

            // Nearest point across series, by X — over the RAW points
            // (v3.0.1: the readout reports real measurements, not
            // spline samples).
            string? best = null;
            var bestDistance = double.MaxValue;
            foreach (var series in model.Series)
            {
                foreach (var segment in series.RawSegments)
                {
                    foreach (var p in segment.Points)
                    {
                        var d = Math.Abs(p.X - dataX);
                        if (d < bestDistance)
                        {
                            bestDistance = d;
                            var value = p.Y.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
                            best = model.Categories is { } cats && p.X >= 0 && p.X < cats.Count
                                ? cats[(int)p.X] + ": " + value
                                : series.Title + ": " + value;
                        }
                    }
                }
            }
            CursorText.Text = best ?? string.Empty;
        }
        catch (Exception)
        {
            CursorText.Text = string.Empty;
        }
    }

    private static System.Windows.Media.Color ParseColor(string hex)
    {
        var c = ScottPlot.Color.FromHex(hex);
        return System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B);
    }
}
