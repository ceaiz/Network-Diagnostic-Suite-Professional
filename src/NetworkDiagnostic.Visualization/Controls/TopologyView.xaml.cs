using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NetworkDiagnostic.Domain.Models;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// Interactive topology graph: devices as nodes, verified links as edges.
/// Only discovered information is drawn; relationships are marked verified/unverified by the builder.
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
            marker.Color = node.Kind switch
            {
                "Local" => Colors.SeaGreen,
                "Gateway" => Colors.OrangeRed,
                _ => node.Reachable ? Colors.SteelBlue : Colors.Gray
            };
            // v1.2.0: distinct shapes per device kind — a graphical device "icon".
            marker.Shape = node.Kind switch
            {
                "Local" => MarkerShape.FilledSquare,
                "Gateway" => MarkerShape.FilledDiamond,
                _ => MarkerShape.FilledCircle
            };
            marker.Size = node.Kind switch { "Local" or "Gateway" => 15, _ => 11 };

            // Name label above the node.
            var name = plot.Add.Text(Truncate(node.Label, 34), node.X, node.Y - 0.055);
            name.LabelFontSize = 11;
            name.LabelBold = true;
            name.LabelFontColor = Colors.Black;
            name.LabelBackgroundColor = Colors.White;
            name.LabelBorderColor = Colors.LightGray;
            name.LabelPadding = 3;

            // IP + live latency below the node (v1.2.0 live ping keeps this fresh).
            var detail = node.LatencyMs.HasValue
                ? $"{node.IpAddress}\n{node.LatencyMs:F1} ms"
                : node.IpAddress;
            var sub = plot.Add.Text(detail, node.X, node.Y + 0.06);
            sub.LabelFontSize = 9;
            sub.LabelFontColor = node.Reachable ? Colors.DarkSlateGray : Colors.Gray;
        }
        plot.Axes.SetLimitsX(-0.35, 1.35);
        plot.Axes.SetLimitsY(-0.25, 1.2);
        PlotControl.Refresh();
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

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
        PlotControl.Plot.Axes.SetLimitsY(-0.25, 1.2);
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
