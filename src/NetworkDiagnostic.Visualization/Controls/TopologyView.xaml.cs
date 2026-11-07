using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NetworkDiagnostic.Domain.Models;
using ScottPlot;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// Interactive topology graph: devices as nodes with visible labels, verified links as solid
/// edges and inferred relationships as dashed edges. Only discovered information is drawn.
/// The view restyles itself whenever the WPF theme changes — no interaction required.
/// </summary>
public partial class TopologyView : UserControl
{
    private List<TopologyNode> _nodes = [];
    private TopologyGraph? _lastGraph;
    private string? _lastTitle;

    public TopologyView()
    {
        InitializeComponent();
        PlotControl.MouseLeftButtonUp += OnClick;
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
        if (_lastGraph is not null) SetGraph(_lastGraph, _lastTitle);
    }

    public void SetGraph(TopologyGraph graph, string? title = null)
    {
        _lastGraph = graph;
        _lastTitle = title;
        TitleText.Text = title ?? "Network topology";
        _nodes = [.. graph.Nodes];
        var plot = PlotControl.Plot;
        plot.Clear();
        PlotTheme.Style(plot);
        foreach (var edge in graph.Edges)
        {
            var from = graph.Nodes.FirstOrDefault(n => n.Id == edge.FromId);
            var to = graph.Nodes.FirstOrDefault(n => n.Id == edge.ToId);
            if (from is null || to is null) continue;
            var line = plot.Add.Line(new Coordinates(from.X, from.Y), new Coordinates(to.X, to.Y));
            line.Color = edge.Verified ? Colors.SteelBlue : PlotTheme.CurrentGridColor;
            line.LineWidth = edge.Verified ? 2f : 1.2f;
            line.LinePattern = edge.Verified ? LinePattern.Solid : LinePattern.Dashed;
        }
        foreach (var node in graph.Nodes)
        {
            var marker = plot.Add.Marker(node.X, node.Y);
            marker.Color = node.Kind switch
            {
                "Local" => Colors.SeaGreen,
                "Gateway" => Colors.OrangeRed,
                "Internet" => Colors.Purple,
                _ => node.Reachable ? Colors.SteelBlue : Colors.Gray
            };
            marker.Size = node.Kind switch { "Local" or "Gateway" or "Internet" => 14, _ => 10 };
            marker.Shape = MarkerShape.FilledCircle;
            // A topology without labels is unreadable: every node gets its name/IP next to it.
            var label = plot.Add.Text(node.Label, node.X, node.Y);
            label.LabelFontColor = PlotTheme.CurrentTextColor;
            label.LabelFontSize = 11;
            label.OffsetY = node.Kind is "Local" or "Gateway" or "Internet" ? -22 : -16;
        }
        plot.Axes.SetLimitsX(-0.35, 1.35);
        plot.Axes.SetLimitsY(-0.25, 1.25);
        PlotControl.Refresh();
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
        PlotControl.Plot.Axes.SetLimitsY(-0.25, 1.25);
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
