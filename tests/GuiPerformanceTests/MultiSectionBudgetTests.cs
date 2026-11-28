using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;
using Xunit.Abstractions;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.0 port of the 2.8 multi-section budget: ALL sections' charts on
/// screen together (the app's real simultaneous load) must render a
/// full pass inside the budget. The panels are the production
/// ChartPanel family now (10 ChartPanelViews incl. the gauge-host and
/// category panels, a GaugePanelView, a DonutPanelView and a
/// HeatmapPanelView); the sample is the sum of the panels' own
/// recorded render durations, as in RenderingPerformanceTests.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class MultiSectionBudgetTests
{
    private readonly ITestOutputHelper _output;

    public MultiSectionBudgetTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void All_sections_charts_render_within_budget_together()
    {
        StaAppHost.Run(() =>
        {
            var panel = new WrapPanel();
            var charts = new List<ChartPanelView>();
            for (var i = 0; i < 10; i++)
            {
                var chart = new ChartPanelView { Width = 420, Height = 240, TimeAxis = i != 9 };
                charts.Add(chart);
                panel.Children.Add(chart);
            }
            var gauge = new GaugePanelView { Width = 420, Height = 240 };
            var donut = new DonutPanelView { Width = 420, Height = 240 };
            var heat = new HeatmapPanelView { Width = 420, Height = 240 };
            panel.Children.Add(gauge);
            panel.Children.Add(donut);
            panel.Children.Add(heat);
            var window = new Window
            {
                Content = panel,
                Width = 1400,
                Height = 1000,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false
            };
            window.Show();
            Pump();

            var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);
            List<ChartSeriesSpec> Series(int seed, int count, int points) =>
                Enumerable.Range(0, count).Select(sIdx => new ChartSeriesSpec(
                    $"s{sIdx}", $"s{sIdx}", ChartPalette.SeriesHexAt(sIdx), ChartSeriesKind.Line,
                    Enumerable.Range(0, points).Select(i => new NetworkDiagnostic.Core.Presentation.ChartPoint(
                        baseTime.AddSeconds(i * 5).ToUnixTimeSeconds(), 40 + ((i + seed + sIdx * 3) % 9) * 7)).ToList())).ToList();

            void RenderAll(int shift)
            {
                for (var i = 0; i < 5; i++)
                {
                    charts[i].Title = $"m{i}";
                    charts[i].Specs = Series(shift + i, 2, 120);
                }
                charts[5].Title = "overlay";
                charts[5].Specs = Series(shift, 6, 120);
                charts[6].Title = "tput";
                charts[6].Specs = Series(shift, 2, 120);
                charts[7].Title = "proc";
                charts[7].Specs = Series(shift, 5, 120);
                var dest = Enumerable.Range(0, 10).Select(i => ($"93.184.216.{i + 1}", (double)(1000 - i * 70))).ToList();
                charts[8].Title = "dest";
                charts[8].Specs =
                [
                    new ChartSeriesSpec("dest", "dest", ChartPalette.SeriesHexAt(0), ChartSeriesKind.Line,
                        dest.Select((b, i) => new NetworkDiagnostic.Core.Presentation.ChartPoint(i, b.Item2)).ToList()),
                ];
                charts[8].Options = new ChartPanelOptions(
                    NonNegativeY: true, Categories: dest.Select(b => b.Item1).ToList());
                var countries = new List<(string, double)> { ("US", 900), ("DE", 400), ("IR", 250) };
                charts[9].Title = "country";
                charts[9].Specs =
                [
                    new ChartSeriesSpec("countries", "countries", ChartPalette.SeriesHexAt(0), ChartSeriesKind.Line,
                        countries.Select((b, i) => new NetworkDiagnostic.Core.Presentation.ChartPoint(i, b.Item2)).ToList()),
                ];
                charts[9].Options = new ChartPanelOptions(
                    NonNegativeY: true, Categories: countries.Select(b => b.Item1).ToList());
                gauge.Title = "Quality";
                gauge.Label = "%";
                gauge.Max = 100;
                gauge.Value = 82 + shift % 5;
                donut.Title = "proto";
                donut.Slices = new List<(string, double)> { ("Https", 5200), ("Dns", 320), ("Http", 840) }
                    .Select((x, i) => new DonutSliceSpec(x.Item1, x.Item2, ChartPalette.SeriesHexAt(i))).ToList();
                heat.Title = "heat";
                heat.Values = new double[7, 24];
                heat.RowLabels = Enumerable.Range(0, 7).Select(d => $"d{d}").ToList();
            }

            double PanelsTotal() => charts.Sum(c => c.TotalRenderDuration.TotalMilliseconds)
                + gauge.TotalRenderDuration.TotalMilliseconds
                + donut.TotalRenderDuration.TotalMilliseconds
                + heat.TotalRenderDuration.TotalMilliseconds;

            RenderAll(0); // warm-up
            Pump();

            var samples = new List<double>();
            var wallSamples = new List<double>();
            for (var iteration = 1; iteration <= 20; iteration++)
            {
                var renderBefore = PanelsTotal();
                var watch = Stopwatch.StartNew();
                RenderAll(iteration);
                Pump();
                watch.Stop();
                wallSamples.Add(watch.Elapsed.TotalMilliseconds);
                samples.Add(PanelsTotal() - renderBefore);
            }
            window.Close();

            samples.Sort();
            var avg = samples.Average();
            var p95 = samples[Math.Min(samples.Count - 1, (int)Math.Ceiling(samples.Count * 0.95) - 1)];
            _output.WriteLine(
                $"MULTI-SECTION RENDER (13 panels/pass): avg {avg:F2} ms, p95 {p95:F2} ms over {samples.Count} passes " +
                $"(dispatcher wall avg {wallSamples.Average():F2} ms)");
            foreach (var chart in charts)
                _output.WriteLine(
                    $"  chart renders={chart.RenderCount}, total={chart.TotalRenderDuration.TotalMilliseconds:F1} ms, last={chart.LastRenderDuration.TotalMilliseconds:F2} ms");
            Assert.All(charts, c => Assert.True(c.RenderCount > 0, "a chart never rendered — the measurement is not real"));
            Assert.True(p95 < 250, $"Multi-section render p95 too slow: {p95:F2} ms");
            return true;
        });
    }

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
