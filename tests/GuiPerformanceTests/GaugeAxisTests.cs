using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.Visualization.Controls;
using ScottPlot.WPF;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.8.0 defect-archive item 27 — the owner-reported "Unexpected error" popup
/// "Date axis must have a ITickGenerator generator" (ScottPlot
/// ArgumentException) on gauge charts, broken since the 2.7 chart work.
///
/// Root cause (proven headlessly against ScottPlot 5.0.47 before the fix):
/// ChartView REUSES one Plot across renders and Plot.Clear() clears
/// plottables but NOT axes. A time-series render installs ScottPlot's
/// DateTime bottom axis (Axes.DateTimeTicksBottom()); the gauge and
/// categorical-bars renderers then called Axes.Bottom.SetTicks(...),
/// whose TickGenerator setter rejects the numeric manual generator on a
/// date axis and throws. The fix restores a numeric bottom axis
/// (Axes.NumericTicksBottom()) in RenderGauge/RenderBars before SetTicks,
/// and RenderNow routes any remaining construction failure through the
/// Part A error path (DiagnosticsSink + RenderFailed + inline text)
/// instead of the dispatcher popup.
///
/// Every test builds the plot EXACTLY as the view does — a real ChartView
/// driven through its public Set*/SetKind API on the STA app host — and
/// then forces a full ScottPlot render of the view's own plot
/// (Plot.GetImage), so tick generation itself is exercised, not just
/// construction. One test per chart type, plus the two defect sequences.
/// Windows-CI only (net10.0-windows, real WPF), like the rest of this
/// project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class GaugeAxisTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UtcNow.AddMinutes(-5);

    private static List<TimeSeries> Series() =>
    [
        new TimeSeries("Latency", Enumerable.Range(0, 30)
            .Select(i => new TimePoint(T0.AddSeconds(i * 10), 20 + i % 7 * 15)).ToList())
    ];

    /// <summary>The plot the view built, reached the same way the view's
    /// own code reaches it (the XAML-named WpfPlot field).</summary>
    private static ScottPlot.Plot PlotOf(ChartView chart)
    {
        var field = typeof(ChartView).GetField("PlotControl",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException("ChartView.PlotControl field not found.");
        var control = (WpfPlot)(field.GetValue(chart)
            ?? throw new InvalidOperationException("ChartView.PlotControl is null."));
        return control.Plot;
    }

    /// <summary>Hosts a chart in a shown window (so Loaded/theme wiring runs
    /// exactly as in the app), drives it, and forces a full render.</summary>
    private static void Drive(Action<ChartView> drive)
    {
        StaAppHost.Run(() =>
        {
            var chart = new ChartView();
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
                // Force tick generation + a complete render of the plot the
                // view constructed: the pre-fix ArgumentException fires in
                // SetTicks during construction, and any residual axis fault
                // would fire here.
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

    // ── One construction test per chart type (fresh plot, as the view does) ──

    [Fact]
    public void GaugeAxis_LineChart_ConstructsAndRenders()
        => Drive(chart => chart.SetTimeSeries("Latency (ms)", "ms", Series()));

    [Fact]
    public void GaugeAxis_AreaChart_ConstructsAndRenders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetKind(ChartKind.Area);
        });

    [Fact]
    public void GaugeAxis_BarChartKind_ConstructsAndRenders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetKind(ChartKind.Bar);
        });

    [Fact]
    public void GaugeAxis_StepLineChart_ConstructsAndRenders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetKind(ChartKind.StepLine);
        });

    [Fact]
    public void GaugeAxis_GaugeChart_ConstructsAndRenders()
        => Drive(chart => chart.SetGauge("Current latency (gauge)", "Latency", 123, 500));

    [Fact]
    public void GaugeAxis_CategoricalBars_ConstructsAndRenders()
        => Drive(chart => chart.SetBars("Top destinations (bytes)", "bytes",
            [("93.184.216.1", 900_000), ("93.184.216.2", 500_000), ("93.184.216.3", 250_000)]));

    [Fact]
    public void GaugeAxis_PieChart_ConstructsAndRenders()
        => Drive(chart => chart.SetPie("Protocol share (bytes)",
            [("Https", 5_200_000), ("Dns", 320_000), ("Http", 840_000)]));

    // ── The defect sequences: a numeric-tick render AFTER a time-series
    //    render on the SAME reused plot (the owner's gauge fault) ──

    [Fact]
    public void GaugeAxis_TimeSeriesThenGaugeKind_Renders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetKind(ChartKind.Gauge); // RenderGaugeFromSeries -> RenderGauge -> SetTicks on the date axis
        });

    [Fact]
    public void GaugeAxis_TimeSeriesThenSetGauge_Renders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetGauge("Current latency (gauge)", "Latency", 95, 500);
        });

    [Fact]
    public void GaugeAxis_TimeSeriesThenCategoricalBars_Renders()
        => Drive(chart =>
        {
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetBars("Top destinations (bytes)", "bytes",
                [("93.184.216.1", 900_000), ("93.184.216.2", 500_000)]);
        });

    [Fact]
    public void GaugeAxis_GaugeThenTimeSeriesThenGauge_Renders()
        => Drive(chart =>
        {
            chart.SetGauge("Current latency (gauge)", "Latency", 95, 500);
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
            chart.SetKind(ChartKind.Gauge);
            chart.SetTimeSeries("Latency (ms)", "ms", Series());
        });

    /// <summary>The Part A routing: a chart that somehow still fails to
    /// construct must report through DiagnosticsSink/RenderFailed and show
    /// the error inline — never throw out of the public Set* API into the
    /// dispatcher popup. Simulated by rendering onto a plot whose bottom
    /// axis was pre-poisoned the pre-fix way is no longer possible through
    /// the public API (that IS the fix), so this asserts the sink stays
    /// silent and no RenderFailed fires across the full kind cycle: the
    /// error path must not misfire on healthy charts.</summary>
    [Fact]
    public void GaugeAxis_HealthyKindCycle_ReportsNoRenderFailure()
    {
        var failures = new List<Exception>();
        var sinkMessages = new List<string>();
        var previousSink = ChartView.DiagnosticsSink;
        ChartView.DiagnosticsSink = message => { lock (sinkMessages) sinkMessages.Add(message); };
        try
        {
            Drive(chart =>
            {
                chart.RenderFailed += (_, ex) => { lock (failures) failures.Add(ex); };
                chart.SetTimeSeries("Latency (ms)", "ms", Series());
                foreach (var kind in Enum.GetValues<ChartKind>())
                    chart.SetKind(kind);
                chart.SetGauge("Current latency (gauge)", "Latency", 95, 500);
                chart.SetBars("Top destinations (bytes)", "bytes", [("a", 1), ("b", 2)]);
                chart.SetPie("Protocol share (bytes)", [("Https", 10), ("Dns", 3)]);
                chart.SetTimeSeries("Latency (ms)", "ms", Series());
            });
        }
        finally
        {
            ChartView.DiagnosticsSink = previousSink;
        }
        lock (failures) Assert.Empty(failures);
        lock (sinkMessages) Assert.Empty(sinkMessages);
    }
}
