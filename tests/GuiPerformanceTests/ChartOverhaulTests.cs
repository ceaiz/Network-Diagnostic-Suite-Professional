using System.Reflection;
using System.Windows;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Visualization.Controls;
using ScottPlot.WPF;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.8.0 Part D: construction/render tests for the NEW chart content —
/// the arc gauge (item 11), the min/avg/max band (item 15), the heatmap
/// (item 16), gradient-filled smoothed series with threshold + event
/// markers (items 9/14), the time-range selector (item 13) and the
/// same-shape animation path (item 10). Same pattern as GaugeAxisTests:
/// a real ChartView in a shown window on the STA app host, driven through
/// its public API, then a forced full render (Plot.GetImage) of the
/// view's own plot; a construction failure would surface through
/// ChartView.RenderFailed / DiagnosticsSink and is asserted empty.
/// Windows-CI only, like the rest of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class ChartOverhaulTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UtcNow.AddMinutes(-30);

    private static List<TimeSeries> Series(int points = 60) =>
    [
        new TimeSeries("Latency", Enumerable.Range(0, points)
            .Select(i => new TimePoint(T0.AddSeconds(i * 10), 20 + (i % 9) * 18)).ToList()),
        new TimeSeries("Loss", Enumerable.Range(0, points)
            .Select(i => new TimePoint(T0.AddSeconds(i * 10), i % 23 == 0 ? 100.0 : i % 5)).ToList())
    ];

    private static ScottPlot.Plot PlotOf(ChartView chart)
    {
        var field = typeof(ChartView).GetField("PlotControl",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException("ChartView.PlotControl field not found.");
        var control = (WpfPlot)(field.GetValue(chart)
            ?? throw new InvalidOperationException("ChartView.PlotControl is null."));
        return control.Plot;
    }

    private static void Drive(Action<ChartView> drive)
    {
        var failures = new List<Exception>();
        var sinkMessages = new List<string>();
        var previousSink = ChartView.DiagnosticsSink;
        ChartView.DiagnosticsSink = message => { lock (sinkMessages) sinkMessages.Add(message); };
        try
        {
            StaAppHost.Run(() =>
            {
                var chart = new ChartView();
                chart.RenderFailed += (_, ex) => { lock (failures) failures.Add(ex); };
                var window = new Window
                {
                    Content = chart,
                    Width = 800,
                    Height = 500,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false
                };
                window.Show();
                try
                {
                    drive(chart);
                    var image = PlotOf(chart).GetImage(800, 400);
                    Assert.True(image.Width > 0);
                }
                finally
                {
                    window.Close();
                }
                return true;
            });
        }
        finally
        {
            ChartView.DiagnosticsSink = previousSink;
        }
        lock (failures) Assert.Empty(failures);
        lock (sinkMessages) Assert.Empty(sinkMessages);
    }

    [Fact]
    public void Overhaul_StyledLineWithThresholdAndMarkers_Renders()
        => Drive(chart => chart.SetTimeSeries("Internet latency (ms)", "ms", Series(),
            threshold: 100, markers: [new ChartEventMarker(T0.AddSeconds(230), "Disconnect")]));

    [Fact]
    public void Overhaul_ArcGauge_Renders()
        => Drive(chart => chart.SetGauge("Current latency (gauge)", "Latency", 123, 500));

    [Fact]
    public void Overhaul_ArcGaugeInvertedZones_Renders()
        => Drive(chart => chart.SetGauge("Quality score", "Score", 82, 100, invertZones: true));

    [Fact]
    public void Overhaul_ArcGaugeAfterTimeSeries_Renders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Internet latency (ms)", "ms", Series());
            chart.SetGauge("Current latency (gauge)", "Latency", 95, 500);
            // …and back: the frameless gauge must not poison the next
            // cartesian render on the reused plot.
            chart.SetTimeSeries("Internet latency (ms)", "ms", Series());
        });

    [Fact]
    public void Overhaul_Band_Renders()
        => Drive(chart =>
        {
            var band = ChartSeriesMath.BucketBand(
                [.. Series()[0].Points.Select(p => new ChartPoint(p.Time, p.Value))], 30);
            chart.SetBand("Internet latency (ms)", "ms", band, threshold: 100);
        });

    [Fact]
    public void Overhaul_Heatmap_Renders()
        => Drive(chart =>
        {
            var points = Enumerable.Range(0, 200)
                .Select(i => new ChartPoint(T0.AddHours(i % 48).AddMinutes(i), 100 + i % 7 * 500))
                .ToList();
            var (values, labels) = ChartSeriesMath.Heatmap(points, days: 7);
            chart.SetHeatmap("Traffic heatmap (bytes)", values, labels);
        });

    [Fact]
    public void Overhaul_SameShapeUpdate_AnimatesWithoutFailure()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Internet latency (ms)", "ms", Series());
            // Same labels + same point counts: the animation path blends
            // toward this snapshot instead of snapping.
            chart.SetTimeSeries("Internet latency (ms)", "ms", Series());
            chart.SetTimeSeries("Internet latency (ms)", "ms", Series());
        });

    [Fact]
    public void Overhaul_GaugeKindFromSeries_RendersArc()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Internet latency (ms)", "ms", Series());
            chart.SetKind(ChartKind.Gauge);
        });
}
