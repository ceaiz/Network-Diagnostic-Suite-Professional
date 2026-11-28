using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NetworkDiagnostic.Core.Presentation;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// v3.0.0: THE desktop chart renderer. It draws exactly what the
/// shared <see cref="ChartPanelModel"/> decided — final points,
/// segments, axis ranges, legend — and adds nothing of its own:
///
///  • Legend chips are built from the model's legend list (one per
///    series, by construction). ScottPlot's automatic legend is never
///    enabled and no plottable ever gets a LegendText — the 2.9.2
///    defect class (per-segment LegendText producing 2–5 duplicate
///    entries and double-drawn fills) cannot recur here.
///  • Axis limits are set to the model's ranges and every model point
///    is already clamped into them, so no stroke can leave the plot.
///  • Segments are stroked individually: no geometry crosses a gap,
///    and area/band fills exist only inside their segment.
/// </summary>
public partial class ChartPanelView : UserControl
{
    public ChartPanelView()
    {
        InitializeComponent();
        Plot.Plot.HideLegend();
        PlotTheme.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => PlotTheme.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, string theme) => Render();

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(ChartPanelModel), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, _) => ((ChartPanelView)d).Render()));

    /// <summary>The shared chart model to render (built by the page adapter).</summary>
    public ChartPanelModel? Model
    {
        get => (ChartPanelModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, e) => ((ChartPanelView)d).TitleText.Text = (string?)e.NewValue ?? string.Empty));

    /// <summary>Panel title shown above the plot.</summary>
    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty EmptyMessageProperty = DependencyProperty.Register(
        nameof(EmptyMessage), typeof(string), typeof(ChartPanelView),
        new PropertyMetadata(null, (d, _) => ((ChartPanelView)d).Render()));

    /// <summary>Text shown when the model has no data (the empty state).</summary>
    public string? EmptyMessage
    {
        get => (string?)GetValue(EmptyMessageProperty);
        set => SetValue(EmptyMessageProperty, value);
    }

    public static readonly DependencyProperty TimeAxisProperty = DependencyProperty.Register(
        nameof(TimeAxis), typeof(bool), typeof(ChartPanelView),
        new PropertyMetadata(false, (d, _) => ((ChartPanelView)d).Render()));

    /// <summary>True when the model's X values are Unix seconds (date/time axis).</summary>
    public bool TimeAxis
    {
        get => (bool)GetValue(TimeAxisProperty);
        set => SetValue(TimeAxisProperty, value);
    }

    private void Render()
    {
        var plot = Plot.Plot;
        plot.Clear();
        LegendPanel.Children.Clear();

        var model = Model;
        var empty = model is null || model.IsEmpty;
        EmptyText.Visibility = empty && !string.IsNullOrEmpty(EmptyMessage)
            ? Visibility.Visible : Visibility.Collapsed;
        if (empty) EmptyText.Text = EmptyMessage ?? string.Empty;
        if (model is null) { Plot.Refresh(); return; }

        PlotTheme.Style(plot);

        // Legend from the model — exactly one chip per series.
        foreach (var entry in model.Legend)
        {
            var chip = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
            chip.Children.Add(new Rectangle
            {
                Width = 14, Height = 3, VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Fill = new SolidColorBrush(ParseColor(entry.ColorHex)),
            });
            chip.Children.Add(new TextBlock
            {
                Text = entry.Title, FontSize = 11.5, Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
            });
            LegendPanel.Children.Add(chip);
        }
        if (model.IsEmpty) { Plot.Refresh(); return; }

        // ScottPlot date axes use OADate doubles; the model speaks Unix seconds.
        double MapX(double x) => TimeAxis
            ? DateTimeOffset.FromUnixTimeSeconds((long)x).LocalDateTime.ToOADate()
            : x;

        foreach (var series in model.Series)
        {
            var color = ScottPlot.Color.FromHex(series.ColorHex);
            foreach (var segment in series.Segments)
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
                else if (series.Kind == ChartSeriesKind.Area)
                {
                    var zeros = xs.Select(_ => model.YMin).ToArray();
                    var area = plot.Add.FillY(xs, ys, zeros);
                    area.FillStyle.Color = color.WithAlpha(0.28);
                    area.LineWidth = 0;
                }

                var line = plot.Add.Scatter(xs, ys);
                line.Color = color;
                line.LineWidth = 2;
                line.MarkerSize = segment.Points.Count > 200 ? 0 : 3.5f;
                // NO LegendText — ever. The legend lives in the header.
            }
        }

        plot.Axes.SetLimitsX(MapX(model.XMin), MapX(model.XMax));
        plot.Axes.SetLimitsY(model.YMin, model.YMax);
        if (TimeAxis) ApplyTimeAxis(plot, model);
        Plot.Refresh();
    }

    /// <summary>Same-day windows show HH:mm ticks with the date as the axis title (the 2.9.2 rule, kept).</summary>
    private static void ApplyTimeAxis(ScottPlot.Plot plot, ChartPanelModel model)
    {
        var from = DateTimeOffset.FromUnixTimeSeconds((long)model.XMin).LocalDateTime;
        var to = DateTimeOffset.FromUnixTimeSeconds((long)model.XMax).LocalDateTime;
        if (from.Date == to.Date
            && plot.Axes.Bottom.TickGenerator is ScottPlot.TickGenerators.DateTimeAutomatic automatic)
        {
            automatic.LabelFormatter = dt => dt.ToString("HH:mm",
                System.Globalization.CultureInfo.InvariantCulture);
            plot.Axes.Bottom.Label.Text = from.ToString("yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static System.Windows.Media.Color ParseColor(string hex)
    {
        var c = ScottPlot.Color.FromHex(hex);
        return System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B);
    }
}
