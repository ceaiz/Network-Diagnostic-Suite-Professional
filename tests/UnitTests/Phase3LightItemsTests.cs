using System.Text;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Search;
using NetworkDiagnostic.Core.Statistics;
using Xunit;

namespace UnitTests;

/// <summary>v2.6.0 Phase 3 light items: pure-logic coverage for global
/// search (item 7), the speed-test history chart math (item 8), and the
/// new settings fields' defaults (items 6/11).</summary>
public sealed class Phase3LightItemsTests
{
    private static List<GlobalSearchItem> SampleItems() =>
    [
        new(GlobalSearchResultKind.Target, "Gateway", "192.168.1.1 Home", 2),
        new(GlobalSearchResultKind.Target, "Cloudflare", "1.1.1.1 DNS", 2),
        new(GlobalSearchResultKind.LanDevice, "192.168.1.20", "printer.local AA:BB", 5),
        new(GlobalSearchResultKind.HistoryEvent, "1.1.1.1", "Latency Warning spike", 5)
    ];

    [Fact]
    public void GlobalSearch_MatchesTitleAndDetail_CaseInsensitive()
    {
        var hits = GlobalSearch.Search("CLOUDFLARE", SampleItems());
        Assert.Single(hits);
        Assert.Equal(GlobalSearchResultKind.Target, hits[0].Kind);
        Assert.Equal(2, GlobalSearch.Search("192.168", SampleItems()).Count);
    }

    [Fact]
    public void GlobalSearch_BlankQuery_ReturnsNothing()
    {
        Assert.Empty(GlobalSearch.Search("  ", SampleItems()));
        Assert.Empty(GlobalSearch.Search(null, SampleItems()));
    }

    [Fact]
    public void GlobalSearch_GroupsByKindInOrder()
    {
        var hits = GlobalSearch.Search("1", SampleItems());
        Assert.Equal(
            [GlobalSearchResultKind.Target, GlobalSearchResultKind.Target,
             GlobalSearchResultKind.LanDevice, GlobalSearchResultKind.HistoryEvent],
            hits.Select(h => h.Kind).ToArray());
    }

    [Fact]
    public void SpeedChart_BuildsSeriesAndWeeklyAverage()
    {
        var t0 = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var series = SpeedTestChartData.Build(
        [
            new SpeedTestSample(t0, 100, 50),
            new SpeedTestSample(t0.AddDays(1), 200, null),
            new SpeedTestSample(t0.AddDays(8), 300, 70)
        ]);
        Assert.Equal(3, series.Download.Count);
        Assert.Equal(2, series.Upload.Count);
        // Trailing 7-day average over (t-7d, t]: day1 = (100+200)/2 = 150;
        // at day8 the window has slid past both earlier samples, leaving 300.
        Assert.Equal(150, series.WeeklyAverageDownload[1].Value);
        Assert.Equal(300, series.WeeklyAverageDownload[2].Value);
    }

    [Fact]
    public void SpeedChart_EmptyInput_GivesEmptySeries()
    {
        var series = SpeedTestChartData.Build([]);
        Assert.Empty(series.Download);
        Assert.Empty(series.WeeklyAverageDownload);
    }

    [Fact]
    public void NewSettingsFields_DefaultToPreFeatureBehaviour()
    {
        var settings = new AppSettings();
        Assert.Equal(string.Empty, settings.WeeklyReport.OutputFolder);
        Assert.Empty(settings.MonitoringChartKinds);
        // Round-trip through the settings JSON options keeps the new fields.
        var json = System.Text.Json.JsonSerializer.Serialize(settings, AppSettings.JsonOptions);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions);
        Assert.NotNull(back);
        Assert.Equal(string.Empty, back.WeeklyReport.OutputFolder);
    }

    [Fact]
    public void PerfFileLines_UseUtf8RoundTrip()
    {
        // Mirrors the GuiPerformanceTests perf-file write (item 2): lines
        // appended as UTF-8 must read back verbatim.
        var path = Path.Combine(Path.GetTempPath(), "ndsp-perf-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.AppendAllText(path, "INGEST: 20000 packets in 100.0 ms = 200000 pkt/s" + Environment.NewLine, Encoding.UTF8);
            Assert.Contains("INGEST:", File.ReadAllText(path, Encoding.UTF8), StringComparison.Ordinal);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
