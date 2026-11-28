using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NetworkDiagnostic.Core.Presentation;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// v3.0.0: the desktop donut, drawn from <see cref="DonutModel"/>.
/// Slice labels come from the model's label plan: anchors guaranteed
/// non-colliding, or NO direct labels at all (legend mode) — the
/// 2.9.2 defect (Http/Tcp labels printed on top of each other) cannot
/// recur, because the geometry that decides it lives in the shared
/// model and is unit-tested, not in this renderer.
/// </summary>
public partial class DonutPanelView : UserControl
{
    public DonutPanelView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Render();
    }

    public static readonly DependencyProperty SlicesProperty = DependencyProperty.Register(
        nameof(Slices), typeof(IReadOnlyList<DonutSliceSpec>), typeof(DonutPanelView),
        new PropertyMetadata(null, (d, _) => ((DonutPanelView)d).Render()));

    /// <summary>The slices to draw (label, value, colour).</summary>
    public IReadOnlyList<DonutSliceSpec>? Slices
    {
        get => (IReadOnlyList<DonutSliceSpec>?)GetValue(SlicesProperty);
        set => SetValue(SlicesProperty, value);
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DonutPanelView),
        new PropertyMetadata(null, (d, e) => ((DonutPanelView)d).TitleText.Text = (string?)e.NewValue ?? string.Empty));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty EmptyMessageProperty = DependencyProperty.Register(
        nameof(EmptyMessage), typeof(string), typeof(DonutPanelView),
        new PropertyMetadata("No data to display yet.", (d, _) => ((DonutPanelView)d).Render()));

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
        DonutCanvas.Children.Clear();
        LegendPanel.Children.Clear();
        var specs = Slices;
        var w = DonutCanvas.ActualWidth;
        var h = DonutCanvas.ActualHeight;
        if (specs is null || w < 40 || h < 40)
        {
            EmptyText.Visibility = specs is null ? Visibility.Visible : Visibility.Collapsed;
            if (specs is null) EmptyText.Text = EmptyMessage ?? string.Empty;
            return;
        }

        var model = DonutModel.Build(specs, w, h);
        EmptyText.Visibility = model.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (model.IsEmpty) { EmptyText.Text = EmptyMessage ?? string.Empty; return; }

        var cx = w / 2;
        var cy = h / 2;
        var outer = Math.Min(w, h) / 2 - 4;
        var inner = outer * 0.62;

        foreach (var slice in model.Slices)
        {
            if (slice.SweepDeg <= 0) continue;
            DonutCanvas.Children.Add(new Path
            {
                Data = AnnularSector(cx, cy, outer, inner, slice.StartDeg, slice.SweepDeg),
                Fill = new SolidColorBrush(ParseColor(slice.ColorHex)),
            });
        }

        // Legend chips always exist (identity); direct labels are added
        // only when the model's plan guarantees they cannot collide.
        foreach (var slice in model.Slices)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
            chip.Children.Add(new Rectangle
            {
                Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(ParseColor(slice.ColorHex)),
            });
            chip.Children.Add(new TextBlock
            {
                Text = slice.Label + " " + (slice.Fraction * 100).ToString("0", System.Globalization.CultureInfo.CurrentCulture) + "%",
                FontSize = 11.5,
                Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            LegendPanel.Children.Add(chip);
        }

        if (model.LabelMode == DonutLabelMode.Direct)
        {
            foreach (var anchor in model.Anchors)
            {
                var text = new TextBlock
                {
                    Text = anchor.Label, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                };
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(text, anchor.X - text.DesiredSize.Width / 2);
                Canvas.SetTop(text, anchor.Y - text.DesiredSize.Height / 2);
                DonutCanvas.Children.Add(text);
            }
        }
    }

    /// <summary>An annular sector path (donut slice) between two angles, screen coordinates.</summary>
    private static PathGeometry AnnularSector(double cx, double cy, double outer, double inner, double startDeg, double sweepDeg)
    {
        var start = Polar(cx, cy, outer, startDeg);
        var end = Polar(cx, cy, outer, startDeg + sweepDeg);
        var innerEnd = Polar(cx, cy, inner, startDeg + sweepDeg);
        var innerStart = Polar(cx, cy, inner, startDeg);
        var figure = new PathFigure { StartPoint = start, IsClosed = true };
        figure.Segments.Add(new ArcSegment
        {
            Point = end, Size = new Size(outer, outer),
            SweepDirection = SweepDirection.Clockwise, IsLargeArc = sweepDeg > 180,
        });
        figure.Segments.Add(new LineSegment { Point = innerEnd });
        figure.Segments.Add(new ArcSegment
        {
            Point = innerStart, Size = new Size(inner, inner),
            SweepDirection = SweepDirection.Counterclockwise, IsLargeArc = sweepDeg > 180,
        });
        return new PathGeometry([figure]);
    }

    private static Point Polar(double cx, double cy, double r, double deg)
    {
        var rad = deg * Math.PI / 180.0;
        return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
    }

    private static System.Windows.Media.Color ParseColor(string hex)
    {
        var c = ScottPlot.Color.FromHex(hex);
        return System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B);
    }
}
