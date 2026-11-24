using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NetworkDiagnostic.Core.Utils;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// One plottable traceroute hop for <see cref="RouteMapView"/>. Deliberately decoupled
/// from the traceroute and GeoIP models: the caller joins hop results with geolocation
/// results and hands the control this flat list. Hops without coordinates stay in the
/// caller's list UI and are simply omitted from the map.
/// </summary>
public sealed record RouteMapPoint(string Label, string? Ip, double? Lat, double? Lon, double? RttMs);

/// <summary>
/// Canvas-based world map for a traceroute: an equirectangular projection (see
/// <see cref="GeoProjection"/>) with a 30° latitude/longitude grid, framed on the route
/// itself rather than the whole world. Located hops are joined by a polyline in hop
/// order and drawn as glowing numbered dots; unlocated hops are omitted.
/// </summary>
public partial class RouteMapView : UserControl
{
    private static readonly Brush GridDark = new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x46));
    private static readonly Brush GridLight = new SolidColorBrush(Color.FromRgb(0xE0, 0xE7, 0xEF));
    private static readonly Brush AxisDark = new SolidColorBrush(Color.FromRgb(0x3A, 0x4E, 0x6E));
    private static readonly Brush AxisLight = new SolidColorBrush(Color.FromRgb(0xC3, 0xCF, 0xDE));
    private static readonly Brush RouteBrush = new SolidColorBrush(Color.FromRgb(0x5B, 0x9B, 0xD5));
    private static readonly Brush DotBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0xFF));
    private static readonly Brush HaloBrush = new SolidColorBrush(Color.FromArgb(70, 0x4C, 0xC3, 0xFF));
    private static readonly Brush LabelDark = new SolidColorBrush(Color.FromRgb(0xB9, 0xC4, 0xD6));
    private static readonly Brush LabelLight = new SolidColorBrush(Color.FromRgb(0x3D, 0x4E, 0x66));

    /// <summary>The hops to plot, in traceroute order. Setting it redraws the map.</summary>
    public static readonly DependencyProperty HopsProperty = DependencyProperty.Register(
        nameof(Hops), typeof(IReadOnlyList<RouteMapPoint>), typeof(RouteMapView),
        new PropertyMetadata(null, OnHopsChanged));

    /// <summary>The hops to plot, in traceroute order (bindable).</summary>
    public IReadOnlyList<RouteMapPoint>? Hops
    {
        get => (IReadOnlyList<RouteMapPoint>?)GetValue(HopsProperty);
        set => SetValue(HopsProperty, value);
    }

    private bool _themeSubscribed;

    public RouteMapView()
    {
        InitializeComponent();
        Surface.SizeChanged += (_, _) => Redraw();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // v2.5 audit fix: the theme subscription used to be one-shot (subscribed
    // in the constructor, removed on the first Unloaded, never restored), so
    // a re-loaded map stopped following theme changes. Subscribe on Loaded,
    // unsubscribe on Unloaded, guarded against double-subscription.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            _themeSubscribed = true;
            PlotTheme.ThemeChanged += OnThemeChanged;
        }
        Redraw();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed) return;
        _themeSubscribed = false;
        PlotTheme.ThemeChanged -= OnThemeChanged;
    }

    /// <summary>Sets the hops imperatively (parity with <see cref="TopologyView.SetGraph"/>).</summary>
    public void SetHops(IReadOnlyList<RouteMapPoint> hops) => Hops = hops;

    private static void OnHopsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((RouteMapView)d).Redraw();

    private void OnThemeChanged(object? sender, string theme) => Redraw();

    private void Redraw()
    {
        if (Surface is null) return;
        Surface.Children.Clear();

        var hops = Hops ?? [];
        var located = new List<(RouteMapPoint Point, int Index)>();
        for (var i = 0; i < hops.Count; i++)
            if (hops[i].Lat is not null && hops[i].Lon is not null)
                located.Add((hops[i], i));

        EmptyText.Visibility = located.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var width = Surface.ActualWidth;
        var height = Surface.ActualHeight;
        if (located.Count == 0 || width < 40 || height < 40) return;

        var view = GeoProjection.FrameRoute(
            located.Select(x => (x.Point.Lat!.Value, x.Point.Lon!.Value)).ToList());
        DrawGrid(view, width, height);

        var projected = located
            .Select(x => (Entry: x, Coords: GeoProjection.ProjectInView(x.Point.Lat!.Value, x.Point.Lon!.Value, view, width, height)))
            .ToList();

        if (projected.Count > 1)
        {
            var polyline = new Polyline
            {
                Stroke = RouteBrush,
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round
            };
            foreach (var (_, coords) in projected)
                polyline.Points.Add(new Point(coords.X, coords.Y));
            Panel.SetZIndex(polyline, 1);
            Surface.Children.Add(polyline);
        }

        var labelBrush = PlotTheme.IsDark ? LabelDark : LabelLight;
        foreach (var (entry, coords) in projected)
        {
            var (point, index) = entry;
            var toolTip = $"{index + 1}. {point.Label}"
                + (string.IsNullOrEmpty(point.Ip) ? "" : $" · {point.Ip}")
                + (point.RttMs is not null ? $" · {point.RttMs.Value:F0} ms" : "");

            var halo = new Ellipse
            {
                Width = 20,
                Height = 20,
                Fill = HaloBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(halo, coords.X - 10);
            Canvas.SetTop(halo, coords.Y - 10);
            Panel.SetZIndex(halo, 2);
            Surface.Children.Add(halo);

            var dot = new Ellipse
            {
                Width = 11,
                Height = 11,
                Fill = DotBrush,
                Stroke = Brushes.White,
                StrokeThickness = 1.5,
                ToolTip = toolTip
            };
            Canvas.SetLeft(dot, coords.X - 5.5);
            Canvas.SetTop(dot, coords.Y - 5.5);
            Panel.SetZIndex(dot, 3);
            Surface.Children.Add(dot);

            var number = new TextBlock
            {
                Text = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Width = 24,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(number, coords.X - 12);
            Canvas.SetTop(number, coords.Y - 7.5);
            Panel.SetZIndex(number, 4);
            Surface.Children.Add(number);

            if (!string.IsNullOrWhiteSpace(point.Label))
            {
                var caption = new TextBlock
                {
                    Text = point.Label,
                    FontSize = 10,
                    Foreground = labelBrush,
                    Width = 130,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(caption, coords.X - 65);
                Canvas.SetTop(caption, coords.Y + 9);
                Panel.SetZIndex(caption, 4);
                Surface.Children.Add(caption);
            }
        }
    }

    /// <summary>Draws the 30° graticule for the part of the world inside the current view;
    /// the equator and prime meridian get a slightly stronger line.</summary>
    private void DrawGrid(RouteView view, double width, double height)
    {
        var gridBrush = PlotTheme.IsDark ? GridDark : GridLight;
        var axisBrush = PlotTheme.IsDark ? AxisDark : AxisLight;
        var minLon = view.CenterLon - view.LonSpan / 2.0;
        var maxLon = view.CenterLon + view.LonSpan / 2.0;
        var minLat = Math.Max(view.CenterLat - view.LatSpan / 2.0, -GeoProjection.MaxLatitude);
        var maxLat = Math.Min(view.CenterLat + view.LatSpan / 2.0, GeoProjection.MaxLatitude);

        for (var lon = Math.Ceiling(minLon / 30.0) * 30.0; lon <= maxLon; lon += 30.0)
        {
            var (xTop, yTop) = GeoProjection.ProjectInView(maxLat, lon, view, width, height);
            var (xBottom, yBottom) = GeoProjection.ProjectInView(minLat, lon, view, width, height);
            AddGridLine(xTop, yTop, xBottom, yBottom, lon == 0 ? axisBrush : gridBrush);
        }
        for (var lat = Math.Ceiling(minLat / 30.0) * 30.0; lat <= maxLat; lat += 30.0)
        {
            var (xLeft, yLeft) = GeoProjection.ProjectInView(lat, minLon, view, width, height);
            var (xRight, yRight) = GeoProjection.ProjectInView(lat, maxLon, view, width, height);
            AddGridLine(xLeft, yLeft, xRight, yRight, lat == 0 ? axisBrush : gridBrush);
        }
    }

    private void AddGridLine(double x1, double y1, double x2, double y2, Brush brush)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = brush,
            StrokeThickness = 1,
            IsHitTestVisible = false
        };
        Panel.SetZIndex(line, 0);
        Surface.Children.Add(line);
    }
}
