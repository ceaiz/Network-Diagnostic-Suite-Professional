using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Core.Time;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

public enum ChartKind { Line, Area, Bar, StepLine, Gauge }

/// <summary>A single timestamped measurement.</summary>
public sealed record TimePoint(DateTimeOffset Time, double Value);

/// <summary>A named series of timestamped measurements.</summary>
public sealed record TimeSeries(string Label, IReadOnlyList<TimePoint> Points);

/// <summary>An event marker on a time chart (v2.8.0 item 14): a disconnect,
/// a spike, any moment the chart should flag at a timestamp.</summary>
public sealed record ChartEventMarker(DateTimeOffset Time, string Label);

/// <summary>
/// Unified interactive chart host used by every page: Line / Area / Bar chart kinds
/// (user-selectable per chart), a real time axis for timestamped data, crosshair tooltip
/// with nearest-point readout, built-in zoom/pan, reset and PNG/SVG export.
///
/// v2.8.0 (Part D overhaul — one design language with the web dashboard,
/// driven by Core's ChartPalette/ChartSeriesMath):
///  - line/area series are spline-smoothed (ScottPlot Scatter.Smooth) with a
///    layered-alpha gradient fill under the line (ScottPlot 5.0.47 FillStyle
///    has no native gradient, so the gradient is five FillY bands of
///    increasing opacity toward the line — a true gradient on the web
///    canvas, a banded approximation here, same colours both sides);
///  - data updates ANIMATE: when a new snapshot has the same series shape
///    (same labels, same point counts) the render interpolates X/Y between
///    the displayed snapshot and the new one over ~180 ms instead of
///    jumping; a shape change snaps (documented, no fake smoothness);
///  - the gauge is an ARC gauge with green/yellow/red zones and a digital
///    readout at the centre, replacing the old horizontal bar;
///  - the crosshair tooltip is UNIFIED: one timestamp, every series' value;
///  - a time-range selector (1m / 5m / 1h / 24h / All) sits on the chart;
///  - optional dashed threshold lines and event markers;
///  - two new kinds of content: a min/avg/max latency BAND
///    (<see cref="SetBand"/>) and a HEATMAP (<see cref="SetHeatmap"/>).
/// </summary>
public partial class ChartView : UserControl
{
    private (string Label, double Value, double Max, bool InvertZones)? _gauge;
    private List<TimeSeries> _series = [];
    private List<(string Label, double Value)> _bars = [];
    private List<(string Label, double Value)> _pie = [];
    private List<BandPoint>? _band;
    private (double[,] Values, IReadOnlyList<string> RowLabels)? _heatmap;
    private ChartKind _kind = ChartKind.Line;
    private string _yLabel = "";
    private ChartRange _range = ChartRange.All;
    private double? _threshold;
    private IReadOnlyList<ChartEventMarker> _markers = [];

    // Render throttling: bursts of SetTimeSeries/SetBars calls are coalesced to at
    // most one render per 100 ms; the latest data always wins. (Pages already
    // throttle to 2 renders/s, so this is defense-in-depth for per-sample callers.)
    private DateTime _lastRenderUtc = DateTime.MinValue;
    private bool _renderScheduled;
    private double? _pendingYMin;
    private double? _pendingYMax;

    // Animation state (v2.8.0 item 10): the last series actually displayed,
    // and the in-flight interpolation between it and the newest snapshot.
    private List<TimeSeries>? _displayedSeries;
    private List<TimeSeries>? _animStart;
    private List<TimeSeries>? _animEnd;
    private int _animStep;
    private DispatcherTimer? _animTimer;
    private const int AnimSteps = 6;

    private bool _themeSubscribed;

    public ChartView()
    {
        InitializeComponent();
        KindCombo.SelectedIndex = 0;
        PlotControl.MouseMove += OnMouseMove;
        PlotControl.MouseLeave += (_, _) => CursorText.Text = string.Empty;
        // v2.7.0 (Phase 2, Chunk E1): charts never followed the theme before
        // this — PlotTheme.Style was never called and nothing subscribed to
        // PlotTheme.ThemeChanged here, so axes/grid/legend kept the palette
        // of whichever theme the process started in. Same Loaded/Unloaded
        // subscription pattern as RouteMapView (v2.5 audit fix).
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            _themeSubscribed = true;
            PlotTheme.ThemeChanged += OnThemeChanged;
        }
        PlotTheme.Style(PlotControl.Plot);
        PlotControl.Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // v2.9.0 (Part 0, item 3): persist kind + range so the fresh
        // instance created by the next navigation restores them.
        SaveState();
        if (!_themeSubscribed) return;
        _themeSubscribed = false;
        PlotTheme.ThemeChanged -= OnThemeChanged;
        StopAnimation();
    }

    // ── v2.9.0 (Part 0, item 3): navigation-proof chart state ──────────

    private string? _stateKey;

    /// <summary>Stable identity of this chart (e.g. "Monitoring.Latency").
    /// When set, the chart's kind + range are saved to
    /// <see cref="ChartViewStateStore"/> whenever they change and on
    /// unload, and restored from it as soon as the key is assigned — a
    /// navigation round-trip no longer resets the chart.</summary>
    public string? StateKey
    {
        get => _stateKey;
        set
        {
            _stateKey = value;
            if (value is not null && ChartViewStateStore.TryGet(value, out var state) && state is not null)
                RestoreState(state);
        }
    }

    /// <summary>The state this chart would save right now.</summary>
    public ChartViewState CurrentState => new(_kind, _range);

    private void SaveState()
    {
        if (_stateKey is not null)
            ChartViewStateStore.Save(_stateKey, CurrentState);
    }

    private void RestoreState(ChartViewState state)
    {
        // Kind first (SetKind re-renders with any data already pushed),
        // then the range; both end at the same visual state the user
        // left, instead of defaults that then jump.
        if (state.Kind != _kind) SetKind(state.Kind);
        SetRange(state.Range, render: false);
        if (_series.Count > 0 || _band is not null) RenderNow(null, null);
    }

    // ── v2.9.0 (Part 0, item 2): render cost, measurable per chart ─────

    /// <summary>How many full renders this chart has performed.</summary>
    public int RenderCount { get; private set; }

    /// <summary>Duration of the most recent full render.</summary>
    public TimeSpan LastRenderDuration { get; private set; }

    /// <summary>Cumulative full-render time (per-section render cost).</summary>
    public TimeSpan TotalRenderDuration { get; private set; }

    private void OnThemeChanged(object? sender, string theme)
    {
        // Re-render with the new palette when there is data; an empty plot
        // only needs its (transparent) surface restyled.
        if (_series.Count > 0 || _bars.Count > 0 || _pie.Count > 0 || _gauge is not null
            || _band is not null || _heatmap is not null)
            RenderNow(null, null);
        else
        {
            PlotTheme.Style(PlotControl.Plot);
            PlotControl.Refresh();
        }
    }

    /// <summary>The kind the user currently has selected for this chart.</summary>
    public ChartKind CurrentKind => _kind;

    /// <summary>v2.9.2 (Bug 2): when true, the plotted quantity can
    /// never be negative (latency, packet loss, jitter) — values are
    /// clamped at 0 before drawing so neither data nor rendering can
    /// show a meaningless negative. Set in XAML by the hosts of such
    /// charts.</summary>
    public bool NonNegativeY { get; set; }

    /// <summary>v2.9.2 (Bug 2): after the DateTime axis is installed,
    /// when every visible point falls on a single calendar day the tick
    /// labels show HH:mm only (the old labels repeated the full date —
    /// "11/27/2026" — under every tick) and the date itself is shown
    /// once, as the axis label.</summary>
    private static void ApplyDateAxis(Plot plot, IEnumerable<double> axisValues)
    {
        var days = axisValues
            .Select(x => DateTime.FromOADate(x).Date)
            .Distinct()
            .Take(2)
            .ToList();
        if (days.Count != 1) return;
        if (plot.Axes.Bottom.TickGenerator is ScottPlot.TickGenerators.DateTimeAutomatic automatic)
            automatic.LabelFormatter = dt => dt.ToString("HH:mm",
                System.Globalization.CultureInfo.InvariantCulture);
        plot.Axes.Bottom.Label.Text = days[0].ToString("yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Renders timestamped series on a real time axis with the selected chart kind.
    /// <paramref name="threshold"/> draws a dashed threshold line (item 14);
    /// <paramref name="markers"/> draws event markers at timestamps (item 14).</summary>
    public void SetTimeSeries(string title, string yLabel, IReadOnlyList<TimeSeries> series,
        double? yMin = null, double? yMax = null,
        double? threshold = null, IReadOnlyList<ChartEventMarker>? markers = null)
    {
        TitleText.Text = title;
        _yLabel = yLabel;
        _series = [.. series];
        _bars = [];
        _pie = [];
        _gauge = null;
        _band = null;
        _heatmap = null;
        _threshold = threshold;
        _markers = markers ?? [];
        Render(yMin, yMax);
    }

    /// <summary>Renders a min/avg/max band (v2.8.0 item 15): a shaded range
    /// between the bucket maxima and minima with the smoothed average line
    /// (and its gradient fill) on top, instead of a single bare line.</summary>
    public void SetBand(string title, string yLabel, IReadOnlyList<BandPoint> band,
        double? threshold = null, IReadOnlyList<ChartEventMarker>? markers = null)
    {
        TitleText.Text = title;
        _yLabel = yLabel;
        _band = [.. band];
        _series = [];
        _bars = [];
        _pie = [];
        _gauge = null;
        _heatmap = null;
        _threshold = threshold;
        _markers = markers ?? [];
        KindCombo.IsEnabled = false; // a band has a single representation
        Render(null, null);
    }

    /// <summary>Renders an hour-of-day heatmap (v2.8.0 item 16): rows are
    /// the day labels, columns the 24 hours, cell intensity from the shared
    /// palette ramp (ChartColormap).</summary>
    public void SetHeatmap(string title, double[,] values, IReadOnlyList<string> rowLabels)
    {
        TitleText.Text = title;
        _heatmap = (values, rowLabels);
        _series = [];
        _bars = [];
        _pie = [];
        _gauge = null;
        _band = null;
        _threshold = null;
        _markers = [];
        KindCombo.IsEnabled = false;
        Render(null, null);
    }

    /// <summary>Renders categorical bars (label → value).</summary>
    public void SetBars(string title, string yLabel, IReadOnlyList<(string Label, double Value)> bars,
        double? yMin = null, double? yMax = null)
    {
        TitleText.Text = title;
        _yLabel = yLabel;
        _bars = [.. bars];
        _series = [];
        _pie = [];
        _gauge = null;
        _band = null;
        _heatmap = null;
        _threshold = null;
        _markers = [];
        KindCombo.IsEnabled = false; // categorical bars have a single representation
        Render(yMin, yMax);
    }

    /// <summary>Renders a donut chart (label → value) — v2.4.0, for share-of-total
    /// data such as the Traffic Inspector's protocol share. Slices with a
    /// non-positive value are dropped; the legend carries the labels.</summary>
    public void SetPie(string title, IReadOnlyList<(string Label, double Value)> slices)
    {
        TitleText.Text = title;
        _pie = [.. slices.Where(s => s.Value > 0)];
        _series = [];
        _bars = [];
        _gauge = null;
        _band = null;
        _heatmap = null;
        KindCombo.IsEnabled = false; // a donut has a single representation
        Render(null, null);
    }

    /// <summary>Renders a single current value as an ARC gauge (v2.8.0
    /// item 11, replacing the v2.6.0 bar gauge): a 270° arc with
    /// green/yellow/red zones and the digital readout at the centre.
    /// <paramref name="invertZones"/> flips the zone direction for
    /// higher-is-better values (e.g. a quality score): the good zone then
    /// sits at the high end of the scale.</summary>
    public void SetGauge(string title, string label, double value, double max, bool invertZones = false)
    {
        TitleText.Text = title;
        _gauge = (label, value, max > 0 ? max : 1, invertZones);
        _series = [];
        _bars = [];
        _pie = [];
        _band = null;
        _heatmap = null;
        KindCombo.IsEnabled = false;
        Render(null, null);
    }

    public void Clear(string? title = null)
    {
        TitleText.Text = title ?? string.Empty;
        _series = [];
        _bars = [];
        _pie = [];
        _gauge = null;
        _band = null;
        _heatmap = null;
        StopAnimation();
        _displayedSeries = null;
        PlotControl.Plot.Clear();
        PlotTheme.Style(PlotControl.Plot);
        PlotControl.Refresh();
        UpdateEmptyState();
    }

    private void Render(double? yMin, double? yMax)
    {
        // Animation (item 10): a same-shape time-series update interpolates
        // instead of jumping. Everything else keeps the throttle path.
        // v2.9.0 (Part 0, item 2): the animation is BUDGETED — when the
        // last full render was expensive (a loaded UI thread), animating
        // would queue six more renders behind it, so the update snaps
        // instead until renders are cheap again.
        if (_band is null && _heatmap is null && _gauge is null
            && _series.Count > 0 && CanAnimate(_displayedSeries, _series)
            && LastRenderDuration <= TimeSpan.FromMilliseconds(60))
        {
            StartAnimation(_series);
            return;
        }
        StopAnimation();
        var now = DateTime.UtcNow;
        if (now - _lastRenderUtc < TimeSpan.FromMilliseconds(100))
        {
            // Coalesce the burst: remember the latest limits and render once, shortly.
            _pendingYMin = yMin;
            _pendingYMax = yMax;
            if (_renderScheduled) return;
            _renderScheduled = true;
            _ = Dispatcher.InvokeAsync(() =>
            {
                _renderScheduled = false;
                RenderNow(_pendingYMin, _pendingYMax);
            }, DispatcherPriority.Background);
            return;
        }
        RenderNow(yMin, yMax);
    }

    private static bool CanAnimate(List<TimeSeries>? from, List<TimeSeries> to)
    {
        if (from is null || from.Count != to.Count) return false;
        for (var i = 0; i < from.Count; i++)
        {
            if (!string.Equals(from[i].Label, to[i].Label, StringComparison.Ordinal)) return false;
            if (from[i].Points.Count != to[i].Points.Count || to[i].Points.Count < 2) return false;
        }
        return true;
    }

    private void StartAnimation(List<TimeSeries> target)
    {
        _animStart = _displayedSeries;
        _animEnd = target;
        _animStep = 0;
        if (_animTimer is null)
        {
            _animTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _animTimer.Tick += OnAnimTick;
        }
        _animTimer.Start();
    }

    private void StopAnimation()
    {
        _animTimer?.Stop();
        _animStart = null;
        _animEnd = null;
        _animStep = 0;
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (_animStart is null || _animEnd is null)
        {
            StopAnimation();
            return;
        }
        _animStep++;
        var t = Math.Min(1, (double)_animStep / AnimSteps);
        var eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
        if (t >= 1)
        {
            var end = _animEnd;
            StopAnimation();
            _series = end;
            RenderNow(null, null);
            return;
        }
        _series = Blend(_animStart, _animEnd, eased);
        RenderNow(null, null);
    }

    private static List<TimeSeries> Blend(List<TimeSeries> from, List<TimeSeries> to, double factor)
    {
        var result = new List<TimeSeries>(to.Count);
        for (var s = 0; s < to.Count; s++)
        {
            var points = new List<TimePoint>(to[s].Points.Count);
            for (var i = 0; i < to[s].Points.Count; i++)
            {
                var a = from[s].Points[i];
                var b = to[s].Points[i];
                var ticks = a.Time.UtcTicks + (long)((b.Time.UtcTicks - a.Time.UtcTicks) * factor);
                points.Add(new TimePoint(
                    new DateTimeOffset(ticks, TimeSpan.Zero),
                    a.Value + (b.Value - a.Value) * factor));
            }
            result.Add(new TimeSeries(to[s].Label, points));
        }
        return result;
    }

    /// <summary>v2.8.0 (item 7): sink for chart-construction failures, wired
    /// once by the host (the GUI's App) to the AppDiagnosticsLog. Chart
    /// construction must never escape as a raw DispatcherUnhandledException
    /// "Unexpected error" popup (the pre-2.8 behaviour when the gauge axis
    /// fault fired): RenderNow catches, reports through this sink and the
    /// <see cref="RenderFailed"/> event (the Part A error path — Diagnostics
    /// Log + section error surface), and shows the failure inline instead.</summary>
    public static Action<string>? DiagnosticsSink { get; set; }

    /// <summary>Raised when a chart fails to construct/render; the host page
    /// can surface it through its section error banner. Never throws.</summary>
    public event EventHandler<Exception>? RenderFailed;

    private void RenderNow(double? yMin, double? yMax)
    {
        // v2.9.0 (Part 0, item 2): every full render is timed so a
        // section's render cost is measurable (and the animation budget
        // above has real data to act on).
        var renderStarted = Stopwatch.GetTimestamp();
        try
        {
            RenderNowCore(yMin, yMax);
        }
        finally
        {
            LastRenderDuration = Stopwatch.GetElapsedTime(renderStarted);
            TotalRenderDuration += LastRenderDuration;
            RenderCount++;
        }
    }

    private void RenderNowCore(double? yMin, double? yMax)
    {
        _lastRenderUtc = DateTime.UtcNow;
        KindCombo.IsEnabled = _series.Count > 0;
        RangePanel.Visibility = _series.Count > 0 || _band is not null
            ? Visibility.Visible : Visibility.Collapsed;
        var plot = PlotControl.Plot;
        try
        {
            plot.Clear();
            if (_gauge is { } gauge) RenderGauge(plot, gauge);
            else if (_kind == ChartKind.Gauge && _series.Count > 0) RenderGaugeFromSeries(plot);
            else if (_band is not null) RenderBand(plot);
            else if (_heatmap is not null) RenderHeatmap(plot);
            else if (_series.Count > 0) RenderTimeSeries(plot, yMin, yMax);
            else if (_bars.Count > 0) RenderBars(plot, yMin, yMax);
            else if (_pie.Count > 0) RenderPie(plot);
            // Theme palette (axes/grid/legend) is applied AFTER the plottables:
            // RenderPie switches the plot to frameless/hidden-grid, and Style
            // must not resurrect chrome the renderers deliberately turned off —
            // it only recolours axes text, grid lines and the legend.
            PlotTheme.Style(plot);
            // Gauge and heatmap set their own limits; AutoScale would
            // override the gauge's fixed scale.
            var gaugeActive = _gauge is not null || (_kind == ChartKind.Gauge && _series.Count > 0);
            if (!gaugeActive && _heatmap is null) plot.Axes.AutoScale();
            PlotControl.Refresh();
            if (_series.Count > 0) _displayedSeries = _series;
            UpdateEmptyState();
        }
        catch (Exception ex)
        {
            // v2.8.0 (item 7): a chart-construction failure is a section
            // error, not an app-level "Unexpected error" popup. Report it
            // through the Part A path and show it inline in the chart's own
            // status line; the (possibly partially built) plot is left
            // untouched so the next successful render recovers cleanly.
            var message = $"Chart failed to render: {ex.GetType().Name}: {ex.Message}";
            try { DiagnosticsSink?.Invoke(message); } catch { /* diagnostics must never break a chart */ }
            try { RenderFailed?.Invoke(this, ex); } catch { /* a faulting subscriber must not break the chart */ }
            CursorText.Text = message;
        }
    }

    /// <summary>Restores the cartesian chrome a frameless renderer (gauge,
    /// pie, heatmap) turned off: visible axes, grid on, square-units off.
    /// Plot.Clear() does not reset any of these on the reused plot.</summary>
    private static void RestoreCartesianAxes(Plot plot)
    {
        plot.Axes.Left.IsVisible = true;
        plot.Axes.Right.IsVisible = true;
        plot.Axes.Top.IsVisible = true;
        plot.Axes.Bottom.IsVisible = true;
        plot.Axes.SquareUnits(false);
        plot.ShowGrid();
    }

    private static void RenderGauge(Plot plot, (string Label, double Value, double Max, bool InvertZones) gauge)
    {
        // v2.8.0 (item 11): the arc gauge replaces the v2.6.0 bar gauge.
        // Zones are drawn as three thick arc segments (dim), the value as a
        // full-strength arc in its zone colour, and the digital readout as
        // centred text. The plot is frameless with square units so the arc
        // stays circular; the limits are fixed, so RenderNow skips
        // AutoScale for gauges. No axis ticks are installed here at all —
        // the Phase 1 GaugeAxis fault (SetTicks on a reused date axis)
        // cannot recur on this path; NumericTicksBottom is still restored
        // defensively for whatever renders next on this plot.
        plot.Axes.NumericTicksBottom();
        plot.Axes.Frameless();
        plot.HideGrid();
        plot.Axes.SquareUnits(true);
        var fraction = Math.Clamp(gauge.Value / gauge.Max, 0, 1);
        double ZoneFraction(double f) => gauge.InvertZones ? 1 - f : f;
        // Background zone arcs.
        var boundaries = new[] { 0.0, ChartPalette.GaugeWarnFraction, ChartPalette.GaugeBadFraction, 1.0 };
        for (var z = 0; z < 3; z++)
        {
            var mid = (boundaries[z] + boundaries[z + 1]) / 2;
            AddArc(plot, boundaries[z], boundaries[z + 1], radius: 1.0,
                PlotTheme.ZoneColor(ZoneFraction(mid)).WithAlpha(0.30), lineWidth: 24);
        }
        // Value arc.
        if (fraction > 0.001)
            AddArc(plot, 0, fraction, radius: 1.0,
                PlotTheme.ZoneColor(ZoneFraction(fraction)), lineWidth: 24);
        // Digital readout at the centre.
        var readout = plot.Add.Text($"{gauge.Value:F1}", 0, 0.08);
        readout.LabelFontSize = 30;
        readout.LabelBold = true;
        readout.LabelAlignment = Alignment.MiddleCenter;
        readout.LabelFontColor = PlotTheme.CurrentTextColor;
        var caption = plot.Add.Text(gauge.Label, 0, -0.28);
        caption.LabelFontSize = 13;
        caption.LabelAlignment = Alignment.MiddleCenter;
        caption.LabelFontColor = PlotTheme.CurrentTextColor;
        plot.Axes.SetLimits(-1.35, 1.35, -1.35, 1.35);
    }

    /// <summary>One arc segment of the gauge: fraction f maps to the angle
    /// 225° − 270°·f (lower-left → top → lower-right, a 270° sweep).</summary>
    private static void AddArc(Plot plot, double fromFraction, double toFraction,
        double radius, ScottPlot.Color color, float lineWidth)
    {
        const int steps = 40;
        var points = new Coordinates[Math.Max(2, (int)Math.Ceiling(steps * (toFraction - fromFraction))) + 1];
        for (var i = 0; i < points.Length; i++)
        {
            var f = fromFraction + (toFraction - fromFraction) * i / (points.Length - 1);
            var angle = (225 - 270 * f) * Math.PI / 180;
            points[i] = new Coordinates(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
        }
        var arc = plot.Add.Scatter(points);
        arc.Color = color;
        arc.LineWidth = lineWidth;
        arc.MarkerSize = 0;
        arc.Smooth = false;
    }

    /// <summary>Gauge kind over a time series: shows the latest value.</summary>
    private void RenderGaugeFromSeries(Plot plot)
    {
        var series = _series.FirstOrDefault(s => s.Points.Count > 0);
        if (series is null) return;
        var latest = series.Points[^1].Value;
        var max = Math.Max(10, _series.SelectMany(s => s.Points).Max(pt => pt.Value) * 1.2);
        RenderGauge(plot, (series.Label, latest, max, false));
    }

    private void RenderPie(Plot plot)
    {
        var slices = _pie.Select((s, i) => new PieSlice(s.Value, PlotTheme.SeriesColor(i), s.Label)).ToList();
        var pie = plot.Add.Pie(slices);
        pie.DonutFraction = 0.55;
        plot.Axes.Frameless();
        plot.HideGrid();
        plot.ShowLegend(Alignment.UpperLeft);
    }

    private void UpdateEmptyState()
    {
        var hasData = _gauge is not null || _bars.Count > 0 || _pie.Count > 0
            || _band is { Count: > 0 } || _heatmap is not null
            || _series.Any(s => s.Points.Count > 0);
        EmptyText.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The points of one series after the chart's time-range
    /// selector (item 13) is applied: the window ends at the newest point
    /// across ALL series so every series shares one window.</summary>
    private List<TimePoint> ApplyRange(IReadOnlyList<TimePoint> points)
    {
        if (_range.Window() is not { } window || points.Count == 0) return [.. points];
        var newest = _series.Count > 0
            ? _series.SelectMany(s => s.Points).Max(p => p.Time)
            : points[^1].Time;
        var cutoff = newest - window;
        var kept = points.Where(p => p.Time >= cutoff).ToList();
        // Never filter a series into invisibility: keep its newest point.
        if (kept.Count == 0) kept.Add(points[^1]);
        return kept;
    }

    /// <summary>Layered-alpha gradient fill under a line (item 9): five
    /// FillY bands between successive fractions of the line's height, the
    /// most opaque band nearest the line. (ScottPlot 5.0.47's FillStyle
    /// has no native gradient; the web canvas uses a true gradient with
    /// the same colour.)</summary>
    private static void AddGradientFill(Plot plot, double[] xs, double[] ys, double baseline,
        ScottPlot.Color color, double maxAlpha)
    {
        const int layers = 5;
        for (var layer = 1; layer <= layers; layer++)
        {
            var topFraction = (double)layer / layers;
            var bottomFraction = (double)(layer - 1) / layers;
            var top = ys.Select(y => baseline + (y - baseline) * topFraction).ToArray();
            var bottom = ys.Select(y => baseline + (y - baseline) * bottomFraction).ToArray();
            var fill = plot.Add.FillY(xs, top, bottom);
            fill.FillStyle.Color = color.WithAlpha(maxAlpha * topFraction);
            fill.LineWidth = 0;
        }
    }

    private void RenderTimeSeries(Plot plot, double? yMin, double? yMax)
    {
        RestoreCartesianAxes(plot);
        var hasAny = _series.Any(s => s.Points.Count > 0);
        if (!hasAny) return;

        var kind = _kind;
        for (var s = 0; s < _series.Count; s++)
        {
            var series = _series[s];
            var ranged = ApplyRange(series.Points);
            if (ranged.Count == 0) continue;
            var color = PlotTheme.SeriesColor(s);

            // Decimate very large datasets; keep min/max per bucket so spikes
            // stay visible. v2.5 audit fix: this is a single index pass —
            // the old Skip/Take + OrderBy version was O(n²) and did not
            // actually emit the bucket min/max its comment promised.
            var step = Math.Max(1, ranged.Count / 4000);
            var coordinates = new List<Coordinates>(ranged.Count / step * 2 + 2);
            for (var i = 0; i < ranged.Count; i += step)
            {
                var end = Math.Min(i + step, ranged.Count);
                if (kind == ChartKind.Bar)
                {
                    var first = ranged[i];
                    coordinates.Add(new Coordinates(ToAxis(first.Time), first.Value));
                    continue;
                }
                var minIndex = i;
                var maxIndex = i;
                for (var k = i + 1; k < end; k++)
                {
                    if (ranged[k].Value < ranged[minIndex].Value) minIndex = k;
                    if (ranged[k].Value > ranged[maxIndex].Value) maxIndex = k;
                }
                // Emit in index order so the polyline stays monotonic in X.
                var firstIndex = Math.Min(minIndex, maxIndex);
                var secondIndex = Math.Max(minIndex, maxIndex);
                coordinates.Add(new Coordinates(ToAxis(ranged[firstIndex].Time), ranged[firstIndex].Value));
                if (secondIndex != firstIndex)
                    coordinates.Add(new Coordinates(ToAxis(ranged[secondIndex].Time), ranged[secondIndex].Value));
            }
            var lastPoint = ranged[^1];
            if (coordinates.Count == 0 || coordinates[^1].X != ToAxis(lastPoint.Time))
                coordinates.Add(new Coordinates(ToAxis(lastPoint.Time), lastPoint.Value));

            if (kind == ChartKind.StepLine && coordinates.Count > 1)
            {
                var stepped = new List<Coordinates>(coordinates.Count * 2);
                for (var c = 0; c < coordinates.Count; c++)
                {
                    if (c > 0) stepped.Add(new Coordinates(coordinates[c].X, coordinates[c - 1].Y));
                    stepped.Add(coordinates[c]);
                }
                coordinates = stepped;
            }

            if (kind == ChartKind.Bar)
            {
                var xs = coordinates.Select(c => c.X).ToArray();
                var ys = coordinates.Select(c => c.Y).ToArray();
                var barPlot = plot.Add.Bars(xs, ys);
                var minGap = xs.Length > 1
                    ? Enumerable.Range(1, xs.Length - 1).Min(i => xs[i] - xs[i - 1])
                    : 1.0 / 24;
                var size = Math.Max(minGap * 0.7, 1e-4);
                for (var b = 0; b < barPlot.Bars.Count; b++)
                {
                    barPlot.Bars[b].Size = size;
                    barPlot.Bars[b].FillColor = color.WithOpacity(0.85);
                }
            }
            else
            {
                var xs = coordinates.Select(c => c.X).ToArray();
                var ys = coordinates.Select(c => c.Y).ToArray();
                if (NonNegativeY) ys = ChartSeriesPreparation.ClampNonNegative(ys);
                // v2.9.2 (Bug 2): draw PER SEGMENT — the series is split
                // at gaps > 3× the median sampling interval, so a line
                // or fill never connects clusters hours apart; and the
                // spline is enabled only for a regularly-sampled segment
                // (the old unconditional Smooth=true looped and
                // overshot below zero over sparse/irregular data).
                var segments = ChartSeriesPreparation.SplitSegments(xs);
                foreach (var (start, count) in segments)
                {
                    if (count == 0) continue;
                    var segXs = xs[start..(start + count)];
                    var segYs = ys[start..(start + count)];
                    var segCoords = segXs.Zip(segYs, (x, y) => new Coordinates(x, y)).ToArray();
                    // Gradient fill first (item 9), so the line draws on top.
                    if ((kind is ChartKind.Line or ChartKind.Area) && count > 1)
                    {
                        var baseline = Math.Min(0, segYs.Min());
                        AddGradientFill(plot, segXs, segYs, baseline, color,
                            kind == ChartKind.Area ? 0.55 : 0.30);
                    }
                    var scatter = plot.Add.Scatter(segCoords);
                    scatter.LegendText = series.Label;
                    scatter.Color = color;
                    scatter.LineWidth = 2;
                    scatter.MarkerSize = coordinates.Count > 200 ? 0 : 4;
                    var smooth = kind is ChartKind.Line or ChartKind.Area
                        && ChartSeriesPreparation.ShouldSmooth(xs, start, count);
                    scatter.Smooth = smooth;
                    if (smooth) scatter.SmoothTension = 0.5f;
                }
            }
        }

        RenderThresholdAndMarkers(plot);
        plot.Axes.Left.Label.Text = _yLabel;
        plot.Axes.DateTimeTicksBottom();
        ApplyDateAxis(plot, _series.SelectMany(s => ApplyRange(s.Points)).Select(p => ToAxis(p.Time)));
        plot.ShowLegend(Alignment.UpperLeft);
        if (yMin.HasValue || yMax.HasValue)
            plot.Axes.SetLimitsY(yMin ?? double.NaN, yMax ?? double.NaN);
    }

    private void RenderBand(Plot plot)
    {
        RestoreCartesianAxes(plot);
        var band = _band!;
        if (band.Count == 0) return;
        var ranged = ApplyBandRange(band);
        var xs = ranged.Select(b => ToAxis(b.Time)).ToArray();
        var maxYs = ranged.Select(b => b.Max).ToArray();
        var minYs = ranged.Select(b => b.Min).ToArray();
        if (NonNegativeY)
        {
            maxYs = ChartSeriesPreparation.ClampNonNegative(maxYs);
            minYs = ChartSeriesPreparation.ClampNonNegative(minYs);
        }
        // v2.9.2 (Bug 2): the min–max band is drawn per segment too, so
        // its fill never paints across a sampling gap.
        foreach (var (segStart, segCount) in ChartSeriesPreparation.SplitSegments(xs))
        {
            if (segCount == 0) continue;
            var segXs = xs[segStart..(segStart + segCount)];
            var maxScatter = plot.Add.Scatter(segXs, maxYs[segStart..(segStart + segCount)]);
            var minScatter = plot.Add.Scatter(segXs, minYs[segStart..(segStart + segCount)]);
            foreach (var edge in new[] { maxScatter, minScatter })
            {
                edge.LineWidth = 0;
                edge.MarkerSize = 0;
            }
            var fill = plot.Add.FillY(maxScatter, minScatter);
            fill.FillStyle.Color = PlotTheme.SeriesColor(0).WithAlpha(0.22);
            fill.LegendText = "Min–Max";
        }
        // The average line, with its own gradient fill (item 9+15).
        // v2.9.2 (Bug 2): per-segment like the series path — no fill or
        // spline across sampling gaps, no unconditional smoothing, and
        // no below-zero overshoot for non-negative quantities.
        var avgYs = ranged.Select(b => b.Avg).ToArray();
        if (NonNegativeY) avgYs = ChartSeriesPreparation.ClampNonNegative(avgYs);
        foreach (var (start, count) in ChartSeriesPreparation.SplitSegments(xs))
        {
            if (count == 0) continue;
            var segXs = xs[start..(start + count)];
            var segYs = avgYs[start..(start + count)];
            if (count > 1)
                AddGradientFill(plot, segXs, segYs, Math.Min(0, segYs.Min()), PlotTheme.SeriesColor(0), 0.30);
            var avg = plot.Add.Scatter(segXs, segYs);
            avg.LegendText = "Avg";
            avg.Color = PlotTheme.SeriesColor(0);
            avg.LineWidth = 2;
            avg.MarkerSize = 0;
            var smooth = ChartSeriesPreparation.ShouldSmooth(xs, start, count);
            avg.Smooth = smooth;
            if (smooth) avg.SmoothTension = 0.5f;
        }
        RenderThresholdAndMarkers(plot);
        plot.Axes.Left.Label.Text = _yLabel;
        plot.Axes.DateTimeTicksBottom();
        ApplyDateAxis(plot, xs);
        plot.ShowLegend(Alignment.UpperLeft);
    }

    private List<BandPoint> ApplyBandRange(List<BandPoint> band)
    {
        if (_range.Window() is not { } window || band.Count == 0) return band;
        var cutoff = band[^1].Time - window;
        var kept = band.Where(b => b.Time >= cutoff).ToList();
        return kept.Count == 0 ? [band[^1]] : kept;
    }

    private void RenderHeatmap(Plot plot)
    {
        var (values, rowLabels) = _heatmap!.Value;
        if (values.Length == 0) return;
        plot.Axes.NumericTicksBottom();
        var heat = plot.Add.Heatmap(values);
        heat.Colormap = new ChartColormap();
        heat.CellAlignment = Alignment.LowerLeft;
        heat.FlipVertically = true;
        // Manual ticks: hours across the bottom, day labels on the left.
        // NumericTicksBottom above is the Phase 1 guard — SetTicks here
        // must never land on a reused date axis.
        var hourPositions = Enumerable.Range(0, 24).Select(h => (double)h).ToArray();
        var hourLabels = Enumerable.Range(0, 24)
            .Select(h => h.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        plot.Axes.Bottom.SetTicks(hourPositions, hourLabels);
        var rowPositions = Enumerable.Range(0, rowLabels.Count).Select(r => (double)r).ToArray();
        plot.Axes.Left.SetTicks(rowPositions, [.. rowLabels]);
        plot.Axes.SetLimits(-0.5, 23.5, -0.5, rowLabels.Count - 0.5);
    }

    /// <summary>Dashed threshold line + event markers (item 14), shared by
    /// the time-series and band renderers.</summary>
    private void RenderThresholdAndMarkers(Plot plot)
    {
        if (_threshold is { } threshold)
        {
            var line = plot.Add.HorizontalLine(threshold, 1.5f,
                PlotTheme.BadColor, ScottPlot.LinePattern.Dashed);
            line.LegendText = $"Threshold {threshold:F0}";
        }
        foreach (var marker in _markers.Take(50))
        {
            var x = ToAxis(marker.Time);
            plot.Add.VerticalLine(x, 1f, PlotTheme.WarnColor.WithAlpha(0.55),
                ScottPlot.LinePattern.Dashed);
        }
    }

    private void RenderBars(Plot plot, double? yMin, double? yMax)
    {
        RestoreCartesianAxes(plot);
        if (_bars.Count == 0) return;
        var positions = Enumerable.Range(0, _bars.Count).Select(i => (double)i).ToArray();
        var barPlot = plot.Add.Bars(positions, _bars.Select(b => b.Value).ToArray());
        for (var i = 0; i < barPlot.Bars.Count; i++)
            barPlot.Bars[i].Size = 0.6;
        barPlot.Color = PlotTheme.SeriesColor(0).WithOpacity(0.85);
        // v2.8.0 (item 7, GaugeAxis fault): same reused-plot date-axis trap
        // as RenderGauge — a categorical-bars render after a time-series
        // render on this plot must restore the numeric bottom axis before
        // installing manual ticks.
        plot.Axes.NumericTicksBottom();
        plot.Axes.Bottom.SetTicks(positions, _bars.Select(b => b.Label).ToArray());
        plot.Axes.Left.Label.Text = _yLabel;
        if (yMin.HasValue || yMax.HasValue)
            plot.Axes.SetLimitsY(yMin ?? double.NaN, yMax ?? double.NaN);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        try
        {
            var position = e.GetPosition(PlotControl);
            var pixel = new Pixel((float)position.X, (float)position.Y);
            var coordinates = PlotControl.Plot.GetCoordinates(pixel);

            if (_bars.Count > 0)
            {
                var index = (int)Math.Round(coordinates.X);
                if (index >= 0 && index < _bars.Count)
                    CursorText.Text = $"{_bars[index].Label}: {_bars[index].Value:F2}";
                else CursorText.Text = string.Empty;
                return;
            }

            // Unified crosshair (v2.8.0 item 12): find the anchor timestamp
            // (the plotted point nearest the cursor, in pixel space, across
            // all series — the pre-2.8 binary search per series), then list
            // EVERY series' nearest value at that timestamp in one tooltip,
            // via the same lookup the web tooltip uses
            // (ChartSeriesMath.CrosshairValues).
            TimePoint? anchor = null;
            double bestDistance = 24 * 24; // 24 px snap radius
            foreach (var series in _series)
            {
                var points = series.Points;
                if (points.Count == 0) continue;
                var lo = 0;
                var hi = points.Count - 1;
                while (lo < hi)
                {
                    var mid = lo + (hi - lo) / 2;
                    if (ToAxis(points[mid].Time) < coordinates.X) lo = mid + 1; else hi = mid;
                }
                for (var k = Math.Max(0, lo - 1); k <= Math.Min(points.Count - 1, lo); k++)
                {
                    var point = points[k];
                    var pointPixel = PlotControl.Plot.GetPixel(new Coordinates(ToAxis(point.Time), point.Value));
                    var dx = pointPixel.X - pixel.X;
                    var dy = pointPixel.Y - pixel.Y;
                    var distance = dx * dx + dy * dy;
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        anchor = point;
                    }
                }
            }
            if (anchor is null)
            {
                CursorText.Text = string.Empty;
                return;
            }
            var shared = _series
                .Select(s => (s.Label, Points: (IReadOnlyList<ChartPoint>)[.. s.Points.Select(p => new ChartPoint(p.Time, p.Value))]))
                .ToList();
            var values = ChartSeriesMath.CrosshairValues(shared, anchor.Time);
            var lines = values.Select(v => $"{v.Label}: {v.Point.Value:F2}");
            // Same single policy conversion as the axis (ToAxis), so the
            // tooltip and the axis always show the same local wall time.
            CursorText.Text = $"{TimestampPolicy.ToLocalWallClock(anchor.Time):HH:mm:ss} · "
                + string.Join("  ·  ", lines);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            CursorText.Text = string.Empty;
        }
    }

    /// <summary>Raised when the USER changes the chart kind via the combo
    /// (not by <see cref="SetKind"/>), so pages can persist the choice.</summary>
    public event EventHandler<ChartKind>? KindChanged;

    private void KindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KindCombo.SelectedItem is ComboBoxItem item && Enum.TryParse<ChartKind>(item.Tag?.ToString(), out var kind))
        {
            _kind = kind;
            SaveState();
            KindChanged?.Invoke(this, kind);
            if (_series.Count > 0 || _kind == ChartKind.Gauge) Render(null, null);
        }
    }

    public void SetKind(ChartKind kind)
    {
        _kind = kind;
        SaveState();
        foreach (var obj in KindCombo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag?.ToString(), kind.ToString(), StringComparison.Ordinal))
            {
                KindCombo.SelectedItem = item;
                break;
            }
        }
        if (_series.Count > 0) Render(null, null);
    }

    /// <summary>Time-range selector (item 13): 1m / 5m / 1h / 24h / All.
    /// The labels are units, not prose — identical in every language.</summary>
    private void RangeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button && Enum.TryParse<ChartRange>((sender as Button)?.Tag?.ToString(), out var range))
            SetRange(range);
    }

    /// <summary>Applies a time-range selection: updates the range, the
    /// buttons' emphasis and the saved chart state (v2.9.0 item 3), then
    /// re-renders unless <paramref name="render"/> is false (state
    /// restore renders once at the end).</summary>
    public void SetRange(ChartRange range, bool render = true)
    {
        _range = range;
        foreach (var child in RangePanel.Children)
            if (child is Button b)
                b.FontWeight = Enum.TryParse<ChartRange>(b.Tag?.ToString(), out var br) && br == range
                    ? FontWeights.Bold : FontWeights.Normal;
        SaveState();
        if (render) RenderNow(null, null);
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e)
    {
        PlotControl.Plot.Axes.AutoScale();
        PlotControl.Refresh();
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = SuggestedName("png") };
        if (dialog.ShowDialog() != true) return;
        try { PlotControl.Plot.SavePng(dialog.FileName, 1200, 700); NotifyExport(dialog.FileName); }
        catch (Exception ex) { MessageBox.Show($"Chart export failed: {ex.Message}", "Export error", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ExportSvg_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "SVG vector|*.svg", FileName = SuggestedName("svg") };
        if (dialog.ShowDialog() != true) return;
        try
        {
            PlotControl.Plot.SaveSvg(dialog.FileName, 1200, 700);
            NotifyExport(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"SVG export is not supported for this chart: {ex.Message}", "Export error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void NotifyExport(string path)
    {
        CursorText.Text = "Saved: " + Path.GetFileName(path);
        Exported?.Invoke(this, path);
    }

    private string SuggestedName(string extension) =>
        (string.IsNullOrWhiteSpace(TitleText.Text) ? "chart" : TitleText.Text.Replace(' ', '_')) + "." + extension;

    public event EventHandler<string>? Exported;

    /// <summary>
    /// Converts a timestamp to the ScottPlot datetime axis value. The axis
    /// (DateTimeTicksBottom) labels axis values as naive wall-clock times, so
    /// the value must be the OADate of the LOCAL wall clock — plotting the UTC
    /// clock made the axis disagree with the Windows system clock (and with
    /// this control's own tooltip, which shows local time) by the local UTC
    /// offset. v2.7.0 Phase 0.1: delegate to the single policy conversion in
    /// <see cref="TimestampPolicy"/>.
    /// </summary>
    private static double ToAxis(DateTimeOffset time) => TimestampPolicy.ToAxisValue(time);
}
