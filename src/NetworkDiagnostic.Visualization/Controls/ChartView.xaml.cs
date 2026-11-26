using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NetworkDiagnostic.Core.Time;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

public enum ChartKind { Line, Area, Bar, StepLine, Gauge }

/// <summary>A single timestamped measurement.</summary>
public sealed record TimePoint(DateTimeOffset Time, double Value);

/// <summary>A named series of timestamped measurements.</summary>
public sealed record TimeSeries(string Label, IReadOnlyList<TimePoint> Points);

/// <summary>
/// Unified interactive chart host used by every page: Line / Area / Bar chart kinds
/// (user-selectable per chart), a real time axis for timestamped data, crosshair tooltip
/// with nearest-point readout, built-in zoom/pan, reset and PNG/SVG export.
/// </summary>
public partial class ChartView : UserControl
{
    private static readonly ScottPlot.Color[] Palette =
    [
        ScottPlot.Color.FromHex("#5B9BD5"), ScottPlot.Color.FromHex("#D95757"),
        ScottPlot.Color.FromHex("#37B26C"), ScottPlot.Color.FromHex("#D9A13B"),
        ScottPlot.Color.FromHex("#9B6FD0"), ScottPlot.Color.FromHex("#4EC9D4")
    ];

    private (string Label, double Value, double Max)? _gauge;
    private List<TimeSeries> _series = [];
    private List<(string Label, double Value)> _bars = [];
    private List<(string Label, double Value)> _pie = [];
    private ChartKind _kind = ChartKind.Line;
    private string _yLabel = "";

    // Render throttling: bursts of SetTimeSeries/SetBars calls are coalesced to at
    // most one render per 100 ms; the latest data always wins. (Pages already
    // throttle to 2 renders/s, so this is defense-in-depth for per-sample callers.)
    private DateTime _lastRenderUtc = DateTime.MinValue;
    private bool _renderScheduled;
    private double? _pendingYMin;
    private double? _pendingYMax;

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
        if (!_themeSubscribed) return;
        _themeSubscribed = false;
        PlotTheme.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, string theme)
    {
        // Re-render with the new palette when there is data; an empty plot
        // only needs its (transparent) surface restyled.
        if (_series.Count > 0 || _bars.Count > 0 || _pie.Count > 0 || _gauge is not null)
            RenderNow(null, null);
        else
        {
            PlotTheme.Style(PlotControl.Plot);
            PlotControl.Refresh();
        }
    }

    /// <summary>Renders timestamped series on a real time axis with the selected chart kind.</summary>
    public void SetTimeSeries(string title, string yLabel, IReadOnlyList<TimeSeries> series,
        double? yMin = null, double? yMax = null)
    {
        TitleText.Text = title;
        _yLabel = yLabel;
        _series = [.. series];
        _bars = [];
        _pie = [];
        _gauge = null;
        Render(yMin, yMax);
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
        KindCombo.IsEnabled = false; // a donut has a single representation
        Render(null, null);
    }

    /// <summary>Renders a single current value as a gauge (v2.6.0, item 11):
    /// a bar from 0 to <paramref name="max"/> with the value annotated.</summary>
    public void SetGauge(string title, string label, double value, double max)
    {
        TitleText.Text = title;
        _gauge = (label, value, max > 0 ? max : 1);
        _series = [];
        _bars = [];
        _pie = [];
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
        PlotControl.Plot.Clear();
        PlotTheme.Style(PlotControl.Plot);
        PlotControl.Refresh();
        UpdateEmptyState();
    }

    private void Render(double? yMin, double? yMax)
    {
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

    private void RenderNow(double? yMin, double? yMax)
    {
        _lastRenderUtc = DateTime.UtcNow;
        KindCombo.IsEnabled = _series.Count > 0;
        var plot = PlotControl.Plot;
        plot.Clear();
        if (_gauge is { } gauge) RenderGauge(plot, gauge);
        else if (_kind == ChartKind.Gauge && _series.Count > 0) RenderGaugeFromSeries(plot);
        else if (_series.Count > 0) RenderTimeSeries(plot, yMin, yMax);
        else if (_bars.Count > 0) RenderBars(plot, yMin, yMax);
        else if (_pie.Count > 0) RenderPie(plot);
        // Theme palette (axes/grid/legend) is applied AFTER the plottables:
        // RenderPie switches the plot to frameless/hidden-grid, and Style
        // must not resurrect chrome the renderers deliberately turned off —
        // it only recolours axes text, grid lines and the legend.
        PlotTheme.Style(plot);
        plot.Axes.AutoScale();
        PlotControl.Refresh();
        UpdateEmptyState();
    }

    private void RenderGauge(Plot plot, (string Label, double Value, double Max) gauge)
    {
        var clamped = Math.Clamp(gauge.Value, 0, gauge.Max);
        var barPlot = plot.Add.Bars([0.0], [clamped]);
        barPlot.Bars[0].Size = 0.55;
        barPlot.Bars[0].FillColor = Palette[0].WithOpacity(0.85);
        plot.Add.Annotation(
            $"{gauge.Label}: {gauge.Value:F1} / {gauge.Max:F0}", Alignment.UpperCenter);
        plot.Axes.Bottom.SetTicks([0.0], [gauge.Label]);
        plot.Axes.SetLimitsY(0, gauge.Max);
        plot.Axes.Left.Label.Text = _yLabel;
    }

    /// <summary>Gauge kind over a time series: shows the latest value.</summary>
    private void RenderGaugeFromSeries(Plot plot)
    {
        var series = _series.FirstOrDefault(s => s.Points.Count > 0);
        if (series is null) return;
        var latest = series.Points[^1].Value;
        var max = Math.Max(10, _series.SelectMany(s => s.Points).Max(pt => pt.Value) * 1.2);
        RenderGauge(plot, (series.Label, latest, max));
    }

    private void RenderPie(Plot plot)
    {
        var slices = _pie.Select((s, i) => new PieSlice(s.Value, Palette[i % Palette.Length], s.Label)).ToList();
        var pie = plot.Add.Pie(slices);
        pie.DonutFraction = 0.55;
        plot.Axes.Frameless();
        plot.HideGrid();
        plot.ShowLegend(Alignment.UpperLeft);
    }

    private void UpdateEmptyState()
    {
        var hasData = _gauge is not null || _bars.Count > 0 || _pie.Count > 0 || _series.Any(s => s.Points.Count > 0);
        EmptyText.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderTimeSeries(Plot plot, double? yMin, double? yMax)
    {
        var hasAny = _series.Any(s => s.Points.Count > 0);
        if (!hasAny) return;

        var kind = _kind;
        for (var s = 0; s < _series.Count; s++)
        {
            var series = _series[s];
            if (series.Points.Count == 0) continue;
            var color = Palette[s % Palette.Length];

            // Decimate very large datasets; keep min/max per bucket so spikes
            // stay visible. v2.5 audit fix: this is a single index pass —
            // the old Skip/Take + OrderBy version was O(n²) and did not
            // actually emit the bucket min/max its comment promised.
            var step = Math.Max(1, series.Points.Count / 4000);
            var coordinates = new List<Coordinates>(series.Points.Count / step * 2 + 2);
            for (var i = 0; i < series.Points.Count; i += step)
            {
                var end = Math.Min(i + step, series.Points.Count);
                if (kind == ChartKind.Bar)
                {
                    var first = series.Points[i];
                    coordinates.Add(new Coordinates(ToAxis(first.Time), first.Value));
                    continue;
                }
                var minIndex = i;
                var maxIndex = i;
                for (var k = i + 1; k < end; k++)
                {
                    if (series.Points[k].Value < series.Points[minIndex].Value) minIndex = k;
                    if (series.Points[k].Value > series.Points[maxIndex].Value) maxIndex = k;
                }
                // Emit in index order so the polyline stays monotonic in X.
                var firstIndex = Math.Min(minIndex, maxIndex);
                var secondIndex = Math.Max(minIndex, maxIndex);
                coordinates.Add(new Coordinates(ToAxis(series.Points[firstIndex].Time), series.Points[firstIndex].Value));
                if (secondIndex != firstIndex)
                    coordinates.Add(new Coordinates(ToAxis(series.Points[secondIndex].Time), series.Points[secondIndex].Value));
            }
            var lastPoint = series.Points[^1];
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
                var scatter = plot.Add.Scatter(coordinates.ToArray());
                scatter.LegendText = series.Label;
                scatter.Color = color;
                scatter.LineWidth = 2;
                scatter.MarkerSize = coordinates.Count > 200 ? 0 : 4;

                if (kind == ChartKind.Area && coordinates.Count > 1)
                {
                    var baseline = Math.Min(0, coordinates.Min(c => c.Y));
                    var polygon = coordinates.ToList();
                    polygon.Add(new Coordinates(coordinates[^1].X, baseline));
                    polygon.Add(new Coordinates(coordinates[0].X, baseline));
                    var fill = plot.Add.Polygon([.. polygon]);
                    fill.FillStyle.Color = color.WithOpacity(0.22);
                    fill.LineWidth = 0;
                }
            }
        }

        plot.Axes.Left.Label.Text = _yLabel;
        plot.Axes.DateTimeTicksBottom();
        plot.ShowLegend(Alignment.UpperLeft);
        if (yMin.HasValue || yMax.HasValue)
            plot.Axes.SetLimitsY(yMin ?? double.NaN, yMax ?? double.NaN);
    }

    private void RenderBars(Plot plot, double? yMin, double? yMax)
    {
        if (_bars.Count == 0) return;
        var positions = Enumerable.Range(0, _bars.Count).Select(i => (double)i).ToArray();
        var barPlot = plot.Add.Bars(positions, _bars.Select(b => b.Value).ToArray());
        for (var i = 0; i < barPlot.Bars.Count; i++)
            barPlot.Bars[i].Size = 0.6;
        barPlot.Color = Palette[0].WithOpacity(0.85);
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

            // Nearest-point lookup across all series, in pixel space.
            // v2.5 audit fix: points are time-ordered, so binary-search each
            // series for the mouse X and only test the two neighbours —
            // the old code scanned every point of every series per mouse move.
            TimePoint? best = null;
            string? bestLabel = null;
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
                        best = point;
                        bestLabel = series.Label;
                    }
                }
            }
            // Same single policy conversion as the axis (ToAxis), so the
            // tooltip and the axis always show the same local wall time.
            CursorText.Text = best is null
                ? string.Empty
                : $"{TimestampPolicy.ToLocalWallClock(best.Time):HH:mm:ss} · {bestLabel}: {best.Value:F2}";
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
            KindChanged?.Invoke(this, kind);
            if (_series.Count > 0 || _kind == ChartKind.Gauge) Render(null, null);
        }
    }

    public void SetKind(ChartKind kind)
    {
        _kind = kind;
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
