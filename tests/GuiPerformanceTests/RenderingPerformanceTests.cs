using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;
using Xunit.Abstractions;
using System.Globalization;
using System.Text;

namespace GuiPerformanceTests;

/// <summary>
/// v2.5.0 Phase 3: the first REAL Windows rendering measurement of the
/// Traffic Inspector pipeline. In v2.4.0 only the sandbox-side data
/// pipeline was measured (~47,800 pkt/s synthetic flood, 0.27 ms snapshot
/// round); WPF frame rendering on Windows was never measured. These tests
/// run on the Windows CI job (the project is net10.0-windows and is not
/// part of the Linux job's project list), drive the Inspector's actual
/// per-tick work under a synthetic packet flood — buffer snapshot, filter,
/// row materialization, aggregator snapshots, and ChartView renders of the
/// four Inspector charts inside a real window — and write the measured
/// numbers to the test output (captured in the CI TRX artifact). Budgets
/// are deliberately generous sanity gates for shared CI hardware; the
/// numbers, not the gates, are the deliverable.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class RenderingPerformanceTests
{
    private readonly ITestOutputHelper _output;

    public RenderingPerformanceTests(ITestOutputHelper output) => _output = output;

    // v2.6.0 (Phase 3, item 2): the measured lines are ALSO appended to a
    // plain-text file in a deterministic location (the test assembly's output
    // directory). In v2.5.0 the numbers lived only in test output inside the
    // TRX, and the uploaded artifact retained only one project's TRX, so the
    // INGEST / TICK / CHART RENDER lines were lost. CI uploads this file as
    // its own artifact (gui-performance-results).
    private static readonly string PerfFilePath =
        Path.Combine(AppContext.BaseDirectory, "gui-performance.txt");

    private void RecordPerfLine(string line)
    {
        _output.WriteLine(line);
        File.AppendAllText(PerfFilePath,
            line + Environment.NewLine, Encoding.UTF8);
    }

    private sealed class StubNotifier : IUiNotifier
    {
        public event Action<string>? StatusRequested { add { } remove { } }
        public event Action<string, string>? ToastRequested { add { } remove { } }
        public void SetStatus(string message) { }
        public void ShowToast(string message, string severity) { }
    }

    private sealed class StubSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsFilePath => Path.Combine(Path.GetTempPath(), "ndsp-perf-settings.json");
        public event EventHandler<AppSettings>? SettingsChanged { add { } remove { } }
        public AppSettings Load() => Current;
        public (bool Valid, string Error) Save(AppSettings settings) => (true, "");
        public AppSettings Reset() => Current;
    }

    // v2.9.1 (CI repair): this class used to spin up its OWN STA thread
    // per test, and one test created `new Application()` when
    // Application.Current was null. Running in parallel with the
    // AppHost collection, that raced StaAppHost's one-time
    // `new App()`: WPF allows ONE Application per AppDomain, so the
    // loser threw InvalidOperationException — crashing the test host
    // outright (CI run #148) or killing the host thread before it
    // signalled readiness, which hung every AppHost test behind it
    // (runs #144–#146, cancelled after 30–50 minutes). The class now
    // belongs to the AppHost collection (serialized) and runs on the
    // shared host like every other WPF test here: one App, one
    // dispatcher, created exactly once.
    private static void RunOnSta(Action action) =>
        StaAppHost.Run(() =>
        {
            action();
            return true;
        });

    private static DecodedPacket SyntheticPacket(int i, DateTimeOffset now)
    {
        var source = IPAddress.Parse($"192.168.1.{10 + i % 40}");
        var destination = IPAddress.Parse($"93.184.216.{1 + i % 50}");
        var protocol = (i % 10) switch
        {
            0 => TrafficProtocol.Dns,
            1 => TrafficProtocol.Http,
            2 => TrafficProtocol.Udp,
            3 => TrafficProtocol.Tcp,
            _ => TrafficProtocol.Https
        };
        return new DecodedPacket(now.AddMilliseconds(i), source.ToString(), destination.ToString(),
            40000 + i % 2000, protocol == TrafficProtocol.Dns ? 53 : 443, protocol, 200 + i % 1200,
            IsOutbound: true, [], source, destination);
    }

    private static (double Avg, double P95, double Max) Stats(List<double> samples)
    {
        samples.Sort();
        var avg = samples.Average();
        var p95 = samples[Math.Min(samples.Count - 1, (int)Math.Ceiling(samples.Count * 0.95) - 1)];
        return (avg, p95, samples[^1]);
    }

    [Fact]
    public void InspectorPipeline_UnderSyntheticFlood_MeasuresTickCost()
    {
        RunOnSta(() =>
        {
            using var capture = new LiveCaptureService();
            using var viewModel = new TrafficInspectorViewModel(
                capture, new StubNotifier(), new AppDiagnosticsLog(), new StubSettings());
            Assert.NotNull(viewModel);

            var now = DateTimeOffset.UtcNow;
            const int flood = 20_000;
            var packets = Enumerable.Range(0, flood).Select(i => SyntheticPacket(i, now)).ToArray();

            // Ingest: the engine's per-packet work (ring buffer + aggregator).
            var ingestWatch = Stopwatch.StartNew();
            foreach (var packet in packets)
            {
                capture.Buffer.Add(packet);
                capture.Aggregator.Observe(packet, packet.Protocol == TrafficProtocol.Dns ? "dnsmasq" : "chrome");
            }
            ingestWatch.Stop();
            var packetsPerSecond = flood / Math.Max(ingestWatch.Elapsed.TotalSeconds, 0.001);
            RecordPerfLine($"INGEST: {flood} packets in {ingestWatch.Elapsed.TotalMilliseconds:F1} ms = {packetsPerSecond:F0} pkt/s");

            // Per-tick display work (what RefreshPackets + the chart snapshot
            // reads do every 500 ms / 1 s): snapshot 2000, filter, build the
            // visible 500 rows, read every aggregator snapshot.
            var tickSamples = new List<double>();
            for (var tick = 0; tick < 30; tick++)
            {
                var watch = Stopwatch.StartNew();
                var snapshot = capture.Buffer.Snapshot(2000);
                var rows = new List<PacketRow>(500);
                foreach (var packet in snapshot)
                {
                    var name = packet.Protocol == TrafficProtocol.Dns ? "dnsmasq" : "chrome";
                    if (!PacketListFilter.Matches(packet, name, TrafficProtocol.Https, null, "93.184")) continue;
                    if (rows.Count < 500) rows.Add(new PacketRow(packet, name));
                }
                var throughput = capture.Aggregator.ThroughputSeries(60);
                var processes = capture.Aggregator.ProcessTraffic();
                var share = capture.Aggregator.ProtocolShare();
                var tops = capture.Aggregator.TopDestinations(10);
                watch.Stop();
                Assert.NotEmpty(throughput);
                Assert.NotEmpty(processes);
                Assert.NotEmpty(share);
                Assert.NotEmpty(tops);
                tickSamples.Add(watch.Elapsed.TotalMilliseconds);
            }
            var (avg, p95, max) = Stats(tickSamples);
            RecordPerfLine($"TICK (snapshot+filter+rows+aggregator reads): avg {avg:F2} ms, p95 {p95:F2} ms, max {max:F2} ms over {tickSamples.Count} ticks");
            Assert.True(packetsPerSecond > 20_000, $"Ingest too slow: {packetsPerSecond:F0} pkt/s");
            Assert.True(p95 < 100, $"Tick p95 too slow: {p95:F2} ms");
        });
    }

    [Fact]
    public void InspectorCharts_RenderCost_UnderFloodData()
    {
        RunOnSta(() =>
        {
            // The shared StaAppHost guarantees the one real App.
            Assert.NotNull(Application.Current);
            var throughputChart = new ChartView();
            var processChart = new ChartView();
            var protocolChart = new ChartView();
            var destinationChart = new ChartView();
            var panel = new System.Windows.Controls.StackPanel();
            panel.Children.Add(throughputChart);
            panel.Children.Add(processChart);
            panel.Children.Add(protocolChart);
            panel.Children.Add(destinationChart);
            var window = new Window
            {
                Content = panel,
                Width = 1000,
                Height = 800,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false
            };
            window.Show();
            PumpDispatcher();

            var baseTime = DateTimeOffset.UtcNow.AddMinutes(-1);
            List<TimeSeries> ThroughputData(int shift) =>
            [
                new TimeSeries("Inbound", Enumerable.Range(0, 60).Select(i =>
                    new TimePoint(baseTime.AddSeconds(i), 20_000 + (i + shift) % 7 * 3_000)).ToList()),
                new TimeSeries("Outbound", Enumerable.Range(0, 60).Select(i =>
                    new TimePoint(baseTime.AddSeconds(i), 8_000 + (i + shift) % 5 * 2_000)).ToList())
            ];
            List<TimeSeries> ProcessData(int shift) =>
                Enumerable.Range(0, 5).Select(p => new TimeSeries($"proc{p}", Enumerable.Range(0, 60).Select(i =>
                    new TimePoint(baseTime.AddSeconds(i), 1_000 * (p + 1) + (i + shift) % 4 * 500)).ToList())).ToList();
            List<(string Label, double Value)> ProtocolData() =>
                [("Https", 5_200_000), ("Dns", 320_000), ("Http", 840_000), ("Tcp", 410_000), ("Udp", 150_000)];
            List<(string Label, double Value)> DestinationData() =>
                Enumerable.Range(0, 10).Select(i => ($"93.184.216.{i + 1}", (double)(1_000_000 - i * 70_000))).ToList();

            // Warm-up render (first render pays one-time costs: fonts, plot init).
            RenderAll(0);
            PumpDispatcher();

            // MEASUREMENT (v2.9.0): the sample is the SUM of the charts'
            // own recorded render durations for the pass, NOT the
            // dispatcher wall time — a same-shape update starts
            // ChartView's fixed ~180 ms animation (Render-priority
            // DispatcherTimer) and PumpDispatcher cannot drain until it
            // has played out, so wall time gates the animation, not the
            // rendering. Same correction as MultiSectionBudgetTests
            // (CI runs #137–#139). The 250 ms budget is unchanged.
            var charts = new[] { throughputChart, processChart, protocolChart, destinationChart };
            var samples = new List<double>();
            var wallSamples = new List<double>();
            for (var iteration = 1; iteration <= 30; iteration++)
            {
                var renderBefore = charts.Sum(c => c.TotalRenderDuration.TotalMilliseconds);
                var watch = Stopwatch.StartNew();
                RenderAll(iteration);
                PumpDispatcher();
                watch.Stop();
                wallSamples.Add(watch.Elapsed.TotalMilliseconds);
                samples.Add(charts.Sum(c => c.TotalRenderDuration.TotalMilliseconds) - renderBefore);
            }
            window.Close();
            var (avg, p95, max) = Stats(samples);
            RecordPerfLine($"CHART RENDER (4 Inspector charts, 60-point series, per 1 s tick): avg {avg:F2} ms, p95 {p95:F2} ms, max {max:F2} ms over {samples.Count} renders (dispatcher wall avg {wallSamples.Average():F2} ms — includes the fixed animation playback)");
            Assert.True(p95 < 250, $"Chart render p95 too slow: {p95:F2} ms");

            void RenderAll(int shift)
            {
                throughputChart.SetTimeSeries("Throughput (bytes/s)", "bytes/s", ThroughputData(shift));
                processChart.SetTimeSeries("Per-process traffic (bytes/s)", "bytes/s", ProcessData(shift));
                protocolChart.SetPie("Protocol share (bytes)", ProtocolData());
                destinationChart.SetBars("Top destinations (bytes)", "bytes", DestinationData());
            }
        });
    }

    /// <summary>
    /// v2.8.0 (Part D): the NEW styled chart content — arc gauge, min/avg/max
    /// band with threshold + markers, heatmap, and a 6-series multi-target
    /// overlay with gradient fills + smoothing + animation — must render
    /// inside the same GuiPerformance budget as the pre-overhaul charts
    /// (CHART RENDER p95 &lt; 250 ms). Measured exactly like the Inspector
    /// test above: real ChartViews in a real window, full renders.
    /// </summary>
    [Fact]
    public void StyledCharts_RenderWithinBudget()
    {
        RunOnSta(() =>
        {
            var gaugeChart = new ChartView();
            var bandChart = new ChartView();
            var heatChart = new ChartView();
            var overlayChart = new ChartView();
            var panel = new System.Windows.Controls.StackPanel();
            panel.Children.Add(gaugeChart);
            panel.Children.Add(bandChart);
            panel.Children.Add(heatChart);
            panel.Children.Add(overlayChart);
            var window = new Window
            {
                Content = panel,
                Width = 1000,
                Height = 900,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false
            };
            window.Show();
            PumpDispatcher();

            var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);
            List<BandPoint> BandData(int shift) => ChartSeriesMath.BucketBand(
                [.. Enumerable.Range(0, 300).Select(i => new ChartPoint(
                    baseTime.AddSeconds(i * 2), 30 + (i + shift) % 11 * 14))], 60).ToList();
            (double[,] Values, IReadOnlyList<string> Labels) HeatData() => ChartSeriesMath.Heatmap(
                [.. Enumerable.Range(0, 500).Select(i => new ChartPoint(
                    baseTime.AddHours(i % 72).AddMinutes(i), 1_000 + i % 9 * 2_000))], days: 4);
            List<TimeSeries> OverlayData(int shift) =>
                [.. Enumerable.Range(0, 6).Select(t => new TimeSeries($"target{t}",
                    [.. Enumerable.Range(0, 120).Select(i => new TimePoint(
                        baseTime.AddSeconds(i * 5), 15 + t * 9 + (i + shift) % 7 * 12))]))];

            void RenderAll(int shift)
            {
                gaugeChart.SetGauge("Current latency (gauge)", "Latency", 40 + shift * 3, 500);
                bandChart.SetBand("Internet latency (ms)", "ms", BandData(shift), threshold: 100,
                    markers: [new ChartEventMarker(baseTime.AddMinutes(3), "Disconnect")]);
                var (values, labels) = HeatData();
                heatChart.SetHeatmap("Traffic heatmap (bytes)", values, labels);
                overlayChart.SetTimeSeries("Multi-target latency (ms)", "ms", OverlayData(shift), threshold: 150);
            }

            RenderAll(0);
            PumpDispatcher();

            // MEASUREMENT (v2.9.0): as in the Inspector test above, the
            // sample is the SUM of the charts' recorded render durations
            // for the pass, not dispatcher wall time. This test failed
            // CI runs #139 attempts 1–2 on wall time (p95 250.32 /
            // 262.51 ms) on code identical to the fully green run #138
            // (wall p95 150.42 ms) — the overlay's fixed animation
            // playback plus shared-runner variance, not render cost.
            // The 250 ms budget is unchanged.
            var charts = new[] { gaugeChart, bandChart, heatChart, overlayChart };
            var samples = new List<double>();
            var wallSamples = new List<double>();
            for (var iteration = 1; iteration <= 30; iteration++)
            {
                var renderBefore = charts.Sum(c => c.TotalRenderDuration.TotalMilliseconds);
                var watch = Stopwatch.StartNew();
                RenderAll(iteration);
                PumpDispatcher();
                watch.Stop();
                wallSamples.Add(watch.Elapsed.TotalMilliseconds);
                samples.Add(charts.Sum(c => c.TotalRenderDuration.TotalMilliseconds) - renderBefore);
            }
            window.Close();
            var (avg, p95, max) = Stats(samples);
            RecordPerfLine($"CHART RENDER STYLED (v2.8 arc gauge + band + heatmap + 6-series overlay, per tick): avg {avg:F2} ms, p95 {p95:F2} ms, max {max:F2} ms over {samples.Count} renders (dispatcher wall avg {wallSamples.Average():F2} ms — includes the fixed animation playback)");
            Assert.True(p95 < 250, $"Styled chart render p95 too slow: {p95:F2} ms");
        });
    }

    /// <summary>
    /// v2.6.0 (Phase 3, item 10): startup proxy measurement. This is an
    /// IN-PROCESS INITIALIZATION measurement — the time to construct the
    /// startup-critical view-models/services — NOT a cold-start measurement
    /// (no process launch, no window). The real process-start to
    /// main-window-ready elapsed time is recorded at runtime by
    /// StartupTimeline into the Diagnostics Log.
    /// </summary>
    [Fact]
    public void StartupInitialization_ConstructsStartupCriticalViewModels()
    {
        RunOnSta(() =>
        {
            var watch = Stopwatch.StartNew();
            using var capture = new LiveCaptureService();
            using var inspector = new TrafficInspectorViewModel(
                capture, new StubNotifier(), new AppDiagnosticsLog(), new StubSettings());
            var settings = new StubSettings();
            _ = settings.Load();
            watch.Stop();
            Assert.NotNull(inspector);
            RecordPerfLine(string.Create(CultureInfo.InvariantCulture,
                $"STARTUP INIT (in-process initialization, NOT cold start): {watch.Elapsed.TotalMilliseconds:F1} ms"));
        });
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
