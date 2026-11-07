using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// Interactive chart host: built-in zoom/pan, live cursor readout, PNG/SVG export.
/// Call SetTimeSeries/SetBars again when data changes (auto-refresh is controlled by the caller).
/// Charts restyle themselves whenever the WPF theme changes — no interaction required.
/// </summary>
public partial class ChartView : UserControl
{
    private Action? _rerender;

    public ChartView()
    {
        InitializeComponent();
        PlotControl.MouseMove += OnMouseMove;
        PlotControl.MouseLeave += (_, _) => CursorText.Text = string.Empty;
        PlotTheme.Style(PlotControl.Plot);
        Loaded += (_, _) =>
        {
            PlotTheme.ThemeChanged -= OnThemeChanged;
            PlotTheme.ThemeChanged += OnThemeChanged;
        };
        Unloaded += (_, _) => PlotTheme.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, string theme)
    {
        PlotTheme.Style(PlotControl.Plot);
        _rerender?.Invoke();
    }

    public void Clear(string? title = null)
    {
        TitleText.Text = title ?? string.Empty;
        _rerender = null;
        PlotControl.Plot.Clear();
        PlotControl.Refresh();
    }

    public void SetTimeSeries(string title, string yLabel, IReadOnlyList<(string Label, IReadOnlyList<double> Values)> series, double? yMin = null, double? yMax = null)
    {
        TitleText.Text = title;
        // Remember the request so a theme switch can redraw the same data in the new palette.
        _rerender = () => SetTimeSeries(title, yLabel, series, yMin, yMax);
        var plot = PlotControl.Plot;
        plot.Clear();
        PlotTheme.Style(plot);
        var palette = new[] { Colors.SteelBlue, Colors.OrangeRed, Colors.SeaGreen, Colors.Purple };
        var max = 0;
        for (var s = 0; s < series.Count; s++)
        {
            var values = series[s].Values;
            if (values.Count == 0) continue;
            max = Math.Max(max, values.Count);
            // LTTB keeps peaks/troughs visible while capping the point count for smooth rendering.
            var coordinates = Downsampling.Lttb(values, 1500);
            var scatter = plot.Add.Scatter(coordinates.ToArray());
            scatter.LegendText = series[s].Label;
            scatter.Color = palette[s % palette.Length];
            scatter.LineWidth = 2;
        }
        if (max > 0)
        {
            plot.Axes.Left.Label.Text = yLabel;
            plot.Axes.Bottom.Label.Text = "Sample index";
            if (yMin.HasValue || yMax.HasValue)
                plot.Axes.SetLimitsY(yMin ?? double.NaN, yMax ?? double.NaN);
            plot.ShowLegend();
        }
        plot.Axes.AutoScale();
        PlotControl.Refresh();
    }

    public void SetBars(string title, string yLabel, IReadOnlyList<(string Label, double Value)> bars, double? yMin = null, double? yMax = null)
    {
        TitleText.Text = title;
        _rerender = () => SetBars(title, yLabel, bars, yMin, yMax);
        var plot = PlotControl.Plot;
        plot.Clear();
        PlotTheme.Style(plot);
        if (bars.Count > 0)
        {
            var positions = Enumerable.Range(0, bars.Count).Select(i => (double)i).ToArray();
            var barPlot = plot.Add.Bars(positions, bars.Select(b => b.Value).ToArray());
            for (var i = 0; i < barPlot.Bars.Count; i++)
                barPlot.Bars[i].Size = 0.6;
            plot.Axes.Bottom.SetTicks(positions, bars.Select(b => b.Label).ToArray());
            plot.Axes.Left.Label.Text = yLabel;
            if (yMin.HasValue || yMax.HasValue)
                plot.Axes.SetLimitsY(yMin ?? double.NaN, yMax ?? double.NaN);
        }
        plot.Axes.AutoScale();
        PlotControl.Refresh();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        try
        {
            var position = e.GetPosition(PlotControl);
            var coordinates = PlotControl.Plot.GetCoordinates(new Pixel((float)position.X, (float)position.Y));
            CursorText.Text = $"x: {coordinates.X:F0}   y: {coordinates.Y:F2}";
        }
        catch (ArgumentException)
        {
            CursorText.Text = string.Empty;
        }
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
}
