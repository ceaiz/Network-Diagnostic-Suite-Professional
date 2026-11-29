using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Core.Statistics;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// v3.0.0: the desktop gauge, drawn from the shared
/// <see cref="GaugeModel"/> — the geometry whose stroked bounding box
/// is inside the frame BY CONSTRUCTION (and pinned by unit tests).
/// This replaces the ScottPlot radial gauge whose arc rendered
/// massively oversized on the owner's machine in 2.9.0, 2.9.1 and
/// 2.9.2 (only the arc's edge slivers visible, the value floating in
/// the middle). WPF paths are used directly: centre, radius and sweep
/// come from the model; the value is clamped to the scale before it
/// becomes geometry (a 188.5 reading on a 0–100-style scale can no
/// longer distort the arc).
/// </summary>
public partial class GaugePanelView : UserControl
{
    private const double StrokeWidth = 17;

    public GaugePanelView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Render();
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

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(GaugePanelView),
        new PropertyMetadata(0.0, (d, _) => ((GaugePanelView)d).Render()));

    /// <summary>The gauge value (clamped to [Min, Max] for geometry; the raw value is displayed).</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public static readonly DependencyProperty MinProperty = DependencyProperty.Register(
        nameof(Min), typeof(double), typeof(GaugePanelView),
        new PropertyMetadata(0.0, (d, _) => ((GaugePanelView)d).Render()));

    public double Min
    {
        get => (double)GetValue(MinProperty);
        set => SetValue(MinProperty, value);
    }

    public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(
        nameof(Max), typeof(double), typeof(GaugePanelView),
        new PropertyMetadata(100.0, (d, _) => ((GaugePanelView)d).Render()));

    public double Max
    {
        get => (double)GetValue(MaxProperty);
        set => SetValue(MaxProperty, value);
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(GaugePanelView),
        new PropertyMetadata(null, (d, e) =>
        {
            var view = (GaugePanelView)d;
            view.TitleText.Text = (string?)e.NewValue ?? string.Empty;
            view.TitleText.Visibility = string.IsNullOrEmpty((string?)e.NewValue) ? Visibility.Collapsed : Visibility.Visible;
        }));

    /// <summary>Panel title shown above the gauge.</summary>
    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(GaugePanelView),
        new PropertyMetadata(null, (d, e) => ((GaugePanelView)d).LabelText.Text = (string?)e.NewValue ?? string.Empty));

    public string? Label
    {
        get => (string?)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>True for scores where higher is better (stability): the zone colours invert.</summary>
    public bool Invert { get; set; }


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
        var w = ArcCanvas.ActualWidth;
        var h = ArcCanvas.ActualHeight;
        // One decimal at every magnitude — the established display
        // (the owner's 2.9.x screenshots show 188.5, not 189/188);
        // dropping decimals above 100 silently lost precision.
        ValueText.Text = Value.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
        if (w < 40 || h < 40 || !IsLoaded && w == 0) return;

        var arc = GaugeModel.Compute(w, h, StrokeWidth);
        ArcCanvas.Children.Clear();
        if (arc.Radius <= 0) return;

        var frac = GaugeModel.Fraction(Value, Min, Max);
        var bounds = new[] { 0.0, ChartPalette.GaugeWarnFraction, ChartPalette.GaugeBadFraction, 1.0 };
        for (var z = 0; z < 3; z++)
        {
            var mid = (bounds[z] + bounds[z + 1]) / 2;
            ArcCanvas.Children.Add(ArcPath(arc, bounds[z], bounds[z + 1], ZoneBrush(mid, 0.35)));
        }
        if (frac > 0.003)
            ArcCanvas.Children.Add(ArcPath(arc, 0, frac, ZoneBrush(frac, 1.0)));
    }

    private SolidColorBrush ZoneBrush(double fraction, double alpha)
    {
        var z = Invert ? 1 - fraction : fraction;
        var hex = z < ChartPalette.GaugeWarnFraction ? ChartPalette.GoodHex
            : z < ChartPalette.GaugeBadFraction ? ChartPalette.WarnHex
            : ChartPalette.BadHex;
        var c = ScottPlot.Color.FromHex(hex);
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
            (byte)(alpha * 255), c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    /// <summary>One arc segment path between two scale fractions, from the model's centre/radius.</summary>
    private static Path ArcPath(GaugeArc arc, double fromFraction, double toFraction, Brush stroke)
    {
        var start = PointAt(arc, fromFraction);
        var end = PointAt(arc, toFraction);
        var sweepDeg = (toFraction - fromFraction) * GaugeModel.SweepDeg;
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(arc.Radius, arc.Radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = sweepDeg > 180,
        });
        var geometry = new PathGeometry([figure]);
        return new Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = StrokeWidth,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
    }

    private static Point PointAt(GaugeArc arc, double fraction)
    {
        var rad = (GaugeModel.StartAngleDeg + fraction * GaugeModel.SweepDeg) * Math.PI / 180.0;
        return new Point(
            arc.CenterX + arc.Radius * Math.Cos(rad),
            arc.CenterY + arc.Radius * Math.Sin(rad));
    }
}
