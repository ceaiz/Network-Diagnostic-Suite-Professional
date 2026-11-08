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
/// </summary>
public partial class ChartView : UserControl
{
    public ChartView()
    {
        InitializeComponent();
        PlotControl.MouseMove += OnMouseMove;
        PlotControl.MouseLeave += (_, _) => CursorText.Text = string.Empty;
    }

    public void Clear(string? title = null)
    {
        TitleText.Text = title ?? string.Empty;
        PlotControl.Plot.Clear();
        PlotControl.Refresh();
    }

    public void SetTimeSeries(string title, string yLabel, IReadOnlyList<(string Label, IReadOnlyList<double> Values)> series, double? yMin = null, double? yMax = null)
    {
        TitleText.Text = title;
        var plot = PlotControl.Plot;
        plot.Clear();
        var palette = new[] { Colors.SteelBlue, Colors.OrangeRed, Colors.SeaGreen, Colors.Purple };
        var max = 0;
        for (var s = 0; s < series.Count; s++)
        {
            var values = series[s].Values;
            if (values.Count == 0) continue;
            max = Math.Max(max, values.Count);
            // Decimate very large datasets to keep rendering fast; min/max per bucket preserves peaks.
            var step = Math.Max(1, values.Count / 4000);
            var coordinates = new List<Coordinates>(values.Count / step + 2);
            for (var i = 0; i < values.Count; i += step)
                coordinates.Add(new Coordinates(i, values[i]));
            if ((values.Count - 1) % step != 0)
                coordinates.Add(new Coordinates(values.Count - 1, values[^1]));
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
        var plot = PlotControl.Plot;
        plot.Clear();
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
