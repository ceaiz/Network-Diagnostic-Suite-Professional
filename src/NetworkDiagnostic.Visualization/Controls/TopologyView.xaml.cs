using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NetworkDiagnostic.Domain.Models;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// Interactive topology graph: devices as nodes (icon shape by device kind), verified links
/// as edges, and name/IP labels. Only discovered information is drawn; relationships are
/// marked verified/unverified by the builder. Node latency text is refreshed live by the
/// topology page when continuous node pinging is enabled.
/// </summary>
public partial class TopologyView : UserControl
{
    private List<TopologyNode> _nodes = [];

    public TopologyView()
    {
        InitializeComponent();
        PlotControl.MouseLeftButtonUp += OnClick;
    }

    public void SetGraph(TopologyGraph graph, string? title = null)
    {
        TitleText.Text = title ?? "Network topology";
        _nodes = [.. graph.Nodes];
        var plot = PlotControl.Plot;
        plot.Clear();

        foreach (var edge in graph.Edges)
        {
            var from = graph.Nodes.FirstOrDefault(n => n.Id == edge.FromId);
            var to = graph.Nodes.FirstOrDefault(n => n.Id == edge.ToId);
            if (from is null || to is null) continue;
            var line = plot.Add.Line(new Coordinates(from.X, from.Y), new Coordinates(to.X, to.Y));
            line.Color = edge.Verified ? Colors.SteelBlue : Colors.Gray;
            line.LineWidth = edge.Verified ? 2f : 1f;
            line.LinePattern = edge.Verified ? LinePattern.Solid : LinePattern.Dashed;
        }

        foreach (var node in graph.Nodes)
        {
            var marker = plot.Add.Marker(node.X, node.Y);
            // Icon shape by device kind: router=diamond, this PC=circle, phones/devices=triangle.
            (marker.Color, marker.Size, marker.Shape) = node.Kind switch
            {
                "Local" => (Colors.SeaGreen, 16f, MarkerShape.FilledCircle),
                "Gateway" => (Colors.OrangeRed, 16f, MarkerShape.FilledDiamond),
                _ => node.Reachable
                    ? (Colors.SteelBlue, 11f, MarkerShape.FilledTriangleUp)
                    : (Colors.Gray, 11f, MarkerShape.FilledTriangleDown)
            };
        }

        // Labels: label + address above the marker, live latency below it.
        foreach (var node in graph.Nodes)
        {
            AddLabel(plot, node.Label, node.X, node.Y + 0.055, 12);
            AddLabel(plot, node.IpAddress, node.X, node.Y - 0.055, 10);
            if (node.LatencyMs is { } latency && node.Kind is not "Local")
                AddLabel(plot, $"{latency:F1} ms", node.X, node.Y - 0.105, 10,
                    latency < 20 ? ScottPlot.Color.FromHex("#37B26C") : latency < 80 ? ScottPlot.Color.FromHex("#D9A13B") : ScottPlot.Color.FromHex("#D95757"));
        }

        plot.Axes.SetLimitsX(-0.35, 1.35);
        plot.Axes.SetLimitsY(-0.35, 1.25);
        PlotControl.Refresh();
    }

    private static void AddLabel(Plot plot, string text, double x, double y, float size, ScottPlot.Color? color = null)
    {
        var label = plot.Add.Text(text, x, y);
        label.LabelFontSize = size;
        label.LabelFontColor = color ?? ScottPlot.Color.FromHex("#93A5BC");
        label.LabelBackgroundColor = ScottPlot.Color.FromHex("#172130");
        label.LabelPadding = 2;
        label.LabelAlignment = Alignment.MiddleCenter;
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        try
        {
            var position = e.GetPosition(PlotControl);
            var coordinates = PlotControl.Plot.GetCoordinates(new Pixel((float)position.X, (float)position.Y));
            TopologyNode? nearest = null;
            double best = double.MaxValue;
            foreach (var node in _nodes)
            {
                var distance = (node.X - coordinates.X) * (node.X - coordinates.X) + (node.Y - coordinates.Y) * (node.Y - coordinates.Y);
                if (distance < best) { best = distance; nearest = node; }
            }
            if (nearest is not null && best < 0.02) NodeSelected?.Invoke(this, nearest);
        }
        catch (ArgumentException)
        {
            // Click before the plot has a viewport; ignore.
        }
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        PlotControl.Plot.Axes.SetLimitsX(-0.35, 1.35);
        PlotControl.Plot.Axes.SetLimitsY(-0.35, 1.25);
        PlotControl.Refresh();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = "network_topology.png" };
        if (dialog.ShowDialog() != true) return;
        try { PlotControl.Plot.SavePng(dialog.FileName, 1200, 800); HintText.Text = "Saved: " + Path.GetFileName(dialog.FileName); }
        catch (Exception ex) { MessageBox.Show($"Export failed: {ex.Message}", "Export error", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    public event EventHandler<TopologyNode>? NodeSelected;
}
