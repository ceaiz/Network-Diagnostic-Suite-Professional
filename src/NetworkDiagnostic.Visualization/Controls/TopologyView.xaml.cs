using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using NetworkDiagnostic.Domain.Models;
using Path = System.IO.Path;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// Interactive canvas-based topology map. Nodes are draggable, the wheel zooms, the
/// background pans, node colors show online/offline status, edges carry latency labels,
/// and clicking a node raises <see cref="NodeSelected"/>. Rebuilding the graph keeps
/// positions of nodes that already existed (stable layout during live refreshes).
/// </summary>
public partial class TopologyView : UserControl
{
    private sealed class NodeVisual
    {
        public required TopologyNode Node;
        public required Border Badge;      // colored circle + glyph
        public required TextBlock Label;
        public required Canvas Root;
    }

    private sealed record EdgeVisual(Line Line, TextBlock? Label, string FromId, string ToId, bool Verified);

    private readonly Dictionary<string, NodeVisual> _nodes = [];
    private readonly List<EdgeVisual> _edges = [];
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _translate = new(0, 0);
    private Point _dragStart;
    private Point _nodeDragStart;
    private NodeVisual? _draggedNode;
    private bool _panning;

    private static readonly Brush OnlineBrush = new SolidColorBrush(Color.FromRgb(0x37, 0xB2, 0x6C));
    private static readonly Brush OfflineBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x76, 0x88));
    private static readonly Brush WarningBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0xA1, 0x3B));
    private static readonly Brush DownBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x57, 0x57));
    private static readonly Brush LocalBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5C));
    private static readonly Brush GatewayBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x7B, 0x39));
    private static readonly Brush EdgeSolid = new SolidColorBrush(Color.FromRgb(0x5B, 0x9B, 0xD5));
    private static readonly Brush EdgeDashed = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA6));

    public TopologyView()
    {
        InitializeComponent();
        Surface.RenderTransform = new TransformGroup { Children = { _scale, _translate } };
    }

    public void SetGraph(TopologyGraph graph, string? title = null)
    {
        TitleText.Text = title ?? "Network topology";

        // Keep the user's manual layout: existing nodes retain their canvas position.
        var oldPositions = _nodes.ToDictionary(n => n.Key, n => (n.Value.Node.X, n.Value.Node.Y));
        Surface.Children.Clear();
        _edges.Clear();
        _nodes.Clear();

        foreach (var edge in graph.Edges)
        {
            var from = graph.Nodes.FirstOrDefault(n => n.Id == edge.FromId);
            var to = graph.Nodes.FirstOrDefault(n => n.Id == edge.ToId);
            if (from is null || to is null) continue;
            var line = new Line
            {
                Stroke = edge.Verified ? EdgeSolid : EdgeDashed,
                StrokeThickness = edge.Verified ? 2.2 : 1.2,
                StrokeDashArray = edge.Verified ? null : [3, 3],
                X1 = 0, Y1 = 0, X2 = 0, Y2 = 0
            };
            Panel.SetZIndex(line, 0);
            Surface.Children.Add(line);

            TextBlock? label = null;
            if (edge.Verified && from.LatencyMs is not null)
            {
                label = new TextBlock
                {
                    Text = $"{from.LatencyMs.Value:F0} ms",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xC4, 0xD6)),
                    Background = new SolidColorBrush(Color.FromArgb(140, 0x14, 0x1A, 0x24)),
                    Padding = new Thickness(3, 0, 3, 0)
                };
                Panel.SetZIndex(label, 1);
                Surface.Children.Add(label);
            }
            _edges.Add(new EdgeVisual(line, label, edge.FromId, edge.ToId, edge.Verified));
        }

        foreach (var original in graph.Nodes)
        {
            var node = original;
            if (oldPositions.TryGetValue(node.Id, out var saved))
                node = node with { X = saved.X, Y = saved.Y };

            var badge = new Border
            {
                Width = node.Kind is "Local" or "Gateway" ? 46 : 38,
                Height = node.Kind is "Local" or "Gateway" ? 46 : 38,
                CornerRadius = new CornerRadius(999),
                Background = BrushFor(node),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = GlyphFor(node.Kind),
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = node.Kind is "Local" or "Gateway" ? 18 : 14,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Cursor = Cursors.Hand,
                ToolTip = $"{node.Label} · {node.IpAddress}"
            };
            badge.MouseLeftButtonDown += Node_MouseLeftButtonDown;
            badge.MouseLeftButtonUp += Node_MouseLeftButtonUp;

            var label = new TextBlock
            {
                Text = node.Label + (node.LatencyMs is not null ? $"  ({node.LatencyMs:F0} ms)" : ""),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0xD8, 0xE0, 0xEC)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 150
            };

            var root = new Canvas();
            var host = new StackPanel { Width = 150 };
            host.Children.Add(badge);
            host.Children.Add(label);
            root.Children.Add(host);
            Panel.SetZIndex(root, 2);
            Surface.Children.Add(root);

            var visual = new NodeVisual { Node = node, Badge = badge, Label = label, Root = root };
            _nodes[node.Id] = visual;
            PositionNode(visual);
        }

        foreach (var edge in _edges) PositionEdge(edge);
        EmptyText.Visibility = _nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Live status update: recolors one node and its label without rebuilding the graph.</summary>
    public void UpdateNodeStatus(string nodeId, bool reachable, double? latencyMs)
    {
        if (!_nodes.TryGetValue(nodeId, out var visual)) return;
        var node = visual.Node with
        {
            Reachable = reachable,
            LatencyMs = latencyMs,
            Health = TopologyHealth.Classify(reachable, latencyMs)
        };
        visual.Node = node;
        visual.Badge.Background = BrushFor(node);
        visual.Label.Text = node.Label + (latencyMs is not null ? $"  ({latencyMs:F0} ms)" : "");
        foreach (var edge in _edges.Where(e => e.FromId == nodeId).ToList())
            UpdateEdgeLabel(edge, latencyMs);
    }

    private void UpdateEdgeLabel(EdgeVisual edge, double? latencyMs)
    {
        if (latencyMs is null) return;
        var index = _edges.FindIndex(e => ReferenceEquals(e.Line, edge.Line));
        if (index < 0) return;
        if (edge.Label is null)
        {
            var label = new TextBlock
            {
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xC4, 0xD6)),
                Background = new SolidColorBrush(Color.FromArgb(140, 0x14, 0x1A, 0x24)),
                Padding = new Thickness(3, 0, 3, 0)
            };
            Panel.SetZIndex(label, 1);
            Surface.Children.Add(label);
            edge = edge with { Label = label };
            _edges[index] = edge;
        }
        edge.Label!.Text = $"{latencyMs:F0} ms";
        PositionEdge(edge);
    }

    private static Brush BrushFor(TopologyNode node) => node.Kind switch
    {
        "Local" => LocalBrush,
        "Gateway" => node.Reachable ? GatewayBrush : DownBrush,
        // v2.1.0: device nodes colour by health band — green ok, yellow slow,
        // red critical/down, gray when never measured.
        _ => node.Health switch
        {
            TopologyNodeHealth.Ok => OnlineBrush,
            TopologyNodeHealth.Warning => WarningBrush,
            TopologyNodeHealth.Critical => DownBrush,
            TopologyNodeHealth.Down => DownBrush,
            _ => node.Reachable ? OnlineBrush : OfflineBrush
        }
    };

    private static string GlyphFor(string kind) => kind switch
    {
        "Local" => "\uE7F8",   // laptop
        "Gateway" => "\uE839", // router/globe
        _ => "\uE772"          // generic device
    };

    private void PositionNode(NodeVisual visual)
    {
        var width = Surface.ActualWidth is > 10 and < 8000 ? Surface.ActualWidth : 800;
        var height = Surface.ActualHeight is > 10 and < 8000 ? Surface.ActualHeight : 520;
        var x = visual.Node.X * width - 75;
        var y = visual.Node.Y * height - 44;
        Canvas.SetLeft(visual.Root, x);
        Canvas.SetTop(visual.Root, y);
        visual.Root.Tag = new Point(x + 75, y + 23); // center point for edge geometry
    }

    private void PositionEdge(EdgeVisual edge)
    {
        if (!_nodes.TryGetValue(edge.FromId, out var from) || !_nodes.TryGetValue(edge.ToId, out var to)) return;
        var a = (Point)from.Root.Tag!;
        var b = (Point)to.Root.Tag!;
        edge.Line.X1 = a.X; edge.Line.Y1 = a.Y;
        edge.Line.X2 = b.X; edge.Line.Y2 = b.Y;
        if (edge.Label is not null)
        {
            Canvas.SetLeft(edge.Label, (a.X + b.X) / 2 - 14);
            Canvas.SetTop(edge.Label, (a.Y + b.Y) / 2 - 8);
        }
    }

    private void Node_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border badge) return;
        var visual = _nodes.Values.FirstOrDefault(v => ReferenceEquals(v.Badge, badge));
        if (visual is null) return;
        _draggedNode = visual;
        _dragStart = e.GetPosition(Surface);
        _nodeDragStart = new Point(visual.Node.X, visual.Node.Y);
        badge.CaptureMouse();
        e.Handled = true;
    }

    private void Node_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedNode is null) return;
        _draggedNode.Badge.ReleaseMouseCapture();
        if (e.GetPosition(Surface) == _dragStart) // plain click → select
            NodeSelected?.Invoke(this, _draggedNode.Node);
        _draggedNode = null;
        e.Handled = true;
    }

    private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _panning = true;
        _dragStart = e.GetPosition(this);
        Surface.CaptureMouse();
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggedNode is not null)
        {
            var position = e.GetPosition(Surface);
            var width = Surface.ActualWidth is > 10 and < 8000 ? Surface.ActualWidth : 800;
            var height = Surface.ActualHeight is > 10 and < 8000 ? Surface.ActualHeight : 520;
            var dx = (position.X - _dragStart.X) / width;
            var dy = (position.Y - _dragStart.Y) / height;
            _draggedNode.Node = _draggedNode.Node with
            {
                X = Math.Clamp(_nodeDragStart.X + dx, 0.04, 0.96),
                Y = Math.Clamp(_nodeDragStart.Y + dy, 0.06, 0.94)
            };
            _dragStart = position;
            _nodeDragStart = new Point(_draggedNode.Node.X, _draggedNode.Node.Y);
            PositionNode(_draggedNode);
            foreach (var edge in _edges.Where(e2 => e2.FromId == _draggedNode!.Node.Id || e2.ToId == _draggedNode.Node.Id))
                PositionEdge(edge);
            e.Handled = true;
        }
        else if (_panning)
        {
            var position = e.GetPosition(this);
            _translate.X += position.X - _dragStart.X;
            _translate.Y += position.Y - _dragStart.Y;
            _dragStart = position;
        }
    }

    private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _panning = false;
        Surface.ReleaseMouseCapture();
    }

    private void Surface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.12 : 1 / 1.12;
        var newZoom = Math.Clamp(_scale.ScaleX * factor, 0.4, 3.5);
        _scale.ScaleX = newZoom;
        _scale.ScaleY = newZoom;
        e.Handled = true;
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ApplyZoom(1.2);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ApplyZoom(1 / 1.2);

    private void ApplyZoom(double factor)
    {
        var newZoom = Math.Clamp(_scale.ScaleX * factor, 0.4, 3.5);
        _scale.ScaleX = newZoom;
        _scale.ScaleY = newZoom;
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        _scale.ScaleX = 1; _scale.ScaleY = 1;
        _translate.X = 0; _translate.Y = 0;
        foreach (var visual in _nodes.Values) PositionNode(visual);
        foreach (var edge in _edges) PositionEdge(edge);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = "network_topology.png" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            Surface.UpdateLayout();
            var width = (int)Math.Max(Surface.ActualWidth, 640);
            var height = (int)Math.Max(Surface.ActualHeight, 420);
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(Surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
            HintText.Text = "Saved: " + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Export failed: {ex.Message}", "Export error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public event EventHandler<TopologyNode>? NodeSelected;

    /// <summary>Renders the current canvas to a PNG file at the given path (no dialog).
    /// v2.5 audit fix: failures are surfaced exactly like the dialog export
    /// path instead of escaping through the page's dispatcher callback.</summary>
    public void ExportTo(string filePath)
    {
        try
        {
            Surface.UpdateLayout();
            var width = (int)Math.Max(Surface.ActualWidth, 640);
            var height = (int)Math.Max(Surface.ActualHeight, 420);
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(Surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var stream = File.Create(filePath);
            encoder.Save(stream);
            HintText.Text = "Saved: " + Path.GetFileName(filePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Export failed: {ex.Message}", "Export error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
