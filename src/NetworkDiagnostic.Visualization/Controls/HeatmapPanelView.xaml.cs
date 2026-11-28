using System.Windows;
using System.Windows.Controls;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// v3.0.0: the hour×day traffic heatmap host (the one chart that is
/// not a series chart). Same chrome rules as the ChartPanel family:
/// palette ramp from ChartPalette (via ChartColormap), theme-aware,
/// explicit empty state, no legend machinery. Rendering mirrors the
/// retired ChartView heatmap path exactly (cell alignment, flipped
/// rows, hour/day manual ticks).
/// </summary>
public partial class HeatmapPanelView : UserControl
{
    public HeatmapPanelView()
    {
        InitializeComponent();
        Plot.Plot.HideLegend();
        SubscribeTheme();
        Loaded += (_, _) => SubscribeTheme();
        Unloaded += (_, _) => UnsubscribeTheme();
    }

    // v3.0.0 (§3.1 audit): symmetric theme subscription — see ChartPanelView.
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

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(double[,]), typeof(HeatmapPanelView),
        new PropertyMetadata(null, (d, _) => ((HeatmapPanelView)d).Render()));

    /// <summary>The heat values: [day, hour].</summary>
    public double[,]? Values
    {
        get => (double[,])GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public static readonly DependencyProperty RowLabelsProperty = DependencyProperty.Register(
        nameof(RowLabels), typeof(IReadOnlyList<string>), typeof(HeatmapPanelView),
        new PropertyMetadata(null, (d, _) => ((HeatmapPanelView)d).Render()));

    /// <summary>Day labels for the rows.</summary>
    public IReadOnlyList<string>? RowLabels
    {
        get => (IReadOnlyList<string>?)GetValue(RowLabelsProperty);
        set => SetValue(RowLabelsProperty, value);
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(HeatmapPanelView),
        new PropertyMetadata(null, (d, e) => ((HeatmapPanelView)d).TitleText.Text = (string?)e.NewValue ?? string.Empty));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty EmptyMessageProperty = DependencyProperty.Register(
        nameof(EmptyMessage), typeof(string), typeof(HeatmapPanelView),
        new PropertyMetadata("No data to display yet.", (d, _) => ((HeatmapPanelView)d).Render()));

    public string? EmptyMessage
    {
        get => (string?)GetValue(EmptyMessageProperty);
        set => SetValue(EmptyMessageProperty, value);
    }


    /// <summary>How many times this panel has rendered (performance-budget tests).</summary>
    public int RenderCount { get; private set; }

    /// <summary>Total time spent rendering on this panel (performance-budget tests).</summary>
    public TimeSpan TotalRenderDuration { get; private set; }

    /// <summary>Duration of the most recent render (performance-budget tests).</summary>
    public TimeSpan LastRenderDuration { get; private set; }

    private void Render()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        try { RenderCore(); }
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
        var values = Values;
        var rows = RowLabels ?? [];
        var empty = values is null || values.Length == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) { EmptyText.Text = EmptyMessage ?? string.Empty; Plot.Refresh(); return; }

        PlotTheme.Style(plot);
        plot.Axes.NumericTicksBottom();
        var heat = plot.Add.Heatmap(values!);
        heat.Colormap = new ChartColormap();
        heat.CellAlignment = Alignment.LowerLeft;
        heat.FlipVertically = true;
        var hourPositions = Enumerable.Range(0, 24).Select(h => (double)h).ToArray();
        var hourLabels = Enumerable.Range(0, 24)
            .Select(h => h.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        plot.Axes.Bottom.SetTicks(hourPositions, hourLabels);
        var rowPositions = Enumerable.Range(0, rows.Count).Select(r => (double)r).ToArray();
        plot.Axes.Left.SetTicks(rowPositions, [.. rows]);
        plot.Axes.SetLimits(-0.5, 23.5, -0.5, rows.Count - 0.5);
        Plot.Refresh();
    }
}
