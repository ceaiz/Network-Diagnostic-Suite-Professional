using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.1: rendered-output gates for the §4 smoke findings that CI
/// missed in 3.0.0 —
///  #2 the shared time axis rendered the raw OADate number ("46,355")
///     on every tick because no DateTime axis was ever installed, and
///     the default "All" window compressed the multi-target live
///     session (seeded with 24 h of persisted samples) into a smear;
///  #3 category bars at the axis limits [0, n−1] sat ON the frame
///     edge and their first/last labels were clipped by it;
///  #5/#6 kind switching rendered the SMOOTHED emission (bars at
///     spline samples, a gauge reading the in-progress bucket);
///  #1 the cursor readout lived in the toolbar's layout path, so its
///     text moved the plot under the cursor (hover flicker).
/// Detached layout pass, the house pattern.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class KindAndAxisRenderTests
{
    private static void Host(double width, double height, Action<ChartPanelView> assert)
    {
        StaAppHost.Run(() =>
        {
            var view = new ChartPanelView { Width = width, Height = height };
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            assert(view);
            return true;
        });
    }

    private static ScottPlot.Plot PlotOf(ChartPanelView view) =>
        Assert.IsType<ScottPlot.WPF.WpfPlot>(view.FindName("Plot")).Plot;

    [Fact]
    public void TimeAxis_installs_a_DateTime_axis_with_distinct_time_labels()
    {
        Host(900, 320, view =>
        {
            var baseTime = new DateTimeOffset(DateTime.Today.AddHours(10));
            var t0 = baseTime.ToUnixTimeSeconds();
            view.TimeAxis = true;
            view.Specs =
            [
                new ChartSeriesSpec("lat", "Latency", "#5B9BD5", ChartSeriesKind.Line,
                    Enumerable.Range(0, 30).Select(i => new ChartPoint(t0 + i * 60, 100 + i % 5)).ToList()),
            ];
            var plot = PlotOf(view);
            var generator = Assert.IsType<ScottPlot.TickGenerators.DateTimeAutomatic>(
                plot.Axes.Bottom.TickGenerator);
            Assert.NotNull(generator.LabelFormatter);
            var a = generator.LabelFormatter!(baseTime.LocalDateTime);
            var b = generator.LabelFormatter!(baseTime.LocalDateTime.AddMinutes(10));
            Assert.NotEqual(a, b);
            Assert.Contains(":", a);
            // The 3.0.0 failure rendered the raw OADate integer.
            Assert.DoesNotContain("46", a.Replace(":", "").Replace(" ", ""));
        });
    }

    [Fact]
    public void Default_window_is_the_last_hour_not_all_history()
    {
        Host(900, 320, view =>
        {
            Assert.Equal(NetworkDiagnostic.Core.Statistics.ChartRange.OneHour, view.CurrentState.Range);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var points = new List<ChartPoint>();
            // A previous session 3 h ago (seeded persisted history)…
            for (var i = 0; i < 120; i++) points.Add(new ChartPoint(now - 3 * 3600 + i * 5, 90 + i % 5));
            // …and the live session: the last 3 minutes.
            for (var i = 0; i < 36; i++) points.Add(new ChartPoint(now - 175 + i * 5, 110 + i % 4));
            view.TimeAxis = true;
            view.Specs = [new ChartSeriesSpec("mt-0", "1.1.1.1", "#5B9BD5", ChartSeriesKind.Line, points)];
            var plot = PlotOf(view);
            var spanDays = plot.Axes.Bottom.Max - plot.Axes.Bottom.Min;
            Assert.True(spanDays < 0.06,
                $"axis span {spanDays:F3} days — the default window must frame the last hour, not 3+ hours of seeded history");
            // The live session must be present as a real multi-point
            // line (a segment), not isolated singleton dots.
            var livePoints = plot.GetPlottables().OfType<ScottPlot.Plottables.Scatter>()
                .SelectMany(s => s.Data.GetScatterPoints())
                .Count(p => p.X > DateTimeOffset.FromUnixTimeSeconds(now - 600).LocalDateTime.ToOADate());
            Assert.True(livePoints >= 30, $"only {livePoints} live points rendered");
        });
    }

    [Fact]
    public void Category_axis_is_padded_so_edge_bars_and_labels_fit_the_frame()
    {
        Host(900, 320, view =>
        {
            view.Options = new ChartPanelOptions(
                NonNegativeY: true, Categories: ["United States", "Canada", "Poland"]);
            view.Specs =
            [
                new ChartSeriesSpec("countries", "Countries", "#5B9BD5", ChartSeriesKind.Line,
                    [new ChartPoint(0, 3000), new ChartPoint(1, 500), new ChartPoint(2, 10)]),
            ];
            var plot = PlotOf(view);
            Assert.True(plot.Axes.Bottom.Min < 0,
                $"left limit {plot.Axes.Bottom.Min} — the first bar sits on the frame edge");
            Assert.True(plot.Axes.Bottom.Max > 2,
                $"right limit {plot.Axes.Bottom.Max} — the last bar sits on the frame edge");
        });
    }

    [Fact]
    public void Bar_kind_draws_one_bar_per_raw_point_not_per_spline_sample()
    {
        Host(900, 320, view =>
        {
            view.Specs =
            [
                new ChartSeriesSpec("tp", "Throughput", "#5B9BD5", ChartSeriesKind.Line,
                    Enumerable.Range(0, 60).Select(i => new ChartPoint(i, 100 + (i % 7) * 30)).ToList()),
            ];
            view.SetKind(ChartKind.Bar);
            var plot = PlotOf(view);
            var barCount = plot.GetPlottables().OfType<ScottPlot.Plottables.BarPlot>().Sum(b => b.Bars.Count);
            Assert.Equal(60, barCount);
        });
    }

    [Fact]
    public void Gauge_kind_shows_the_last_completed_bucket_not_the_in_progress_zero()
    {
        Host(900, 320, view =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            view.TimeAxis = true;
            view.Specs =
            [
                new ChartSeriesSpec("inbound", "Inbound", "#5B9BD5", ChartSeriesKind.Line,
                [
                    new ChartPoint(now - 2, 5000),
                    new ChartPoint(now - 1, 4321),
                    new ChartPoint(now, 0), // in-progress second bucket
                ]),
            ];
            view.SetKind(ChartKind.Gauge);
            var gauge = Assert.IsType<GaugePanelView>(view.FindName("GaugeHost"));
            Assert.Equal(4321, gauge.Value);
        });
    }

    [Fact]
    public void Cursor_readout_is_an_overlay_and_never_moves_the_plot()
    {
        Host(420, 300, view =>
        {
            view.Specs =
            [
                new ChartSeriesSpec("lat", "Latency", "#5B9BD5", ChartSeriesKind.Line,
                    Enumerable.Range(0, 20).Select(i => new ChartPoint(i * 5, 20 + i % 5)).ToList()),
            ];
            var plotControl = Assert.IsType<ScottPlot.WPF.WpfPlot>(view.FindName("Plot"));
            var readout = Assert.IsType<TextBlock>(view.FindName("CursorText"));
            // Structural: the readout must not sit inside the toolbar
            // WrapPanel (the 3.0.0 layout path that caused the flicker).
            DependencyObject? node = readout;
            while (node is not null)
            {
                Assert.IsNotType<WrapPanel>(node);
                node = VisualTreeHelper.GetParent(node);
                if (node == view) break;
            }
            var heightBefore = plotControl.ActualHeight;
            readout.Text = "WireguardService: 123456789";
            view.UpdateLayout();
            Assert.Equal(heightBefore, plotControl.ActualHeight, 0.6);
        });
    }
}
