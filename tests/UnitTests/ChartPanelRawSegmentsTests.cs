using NetworkDiagnostic.Core.Presentation;
using Xunit;

namespace UnitTests;

/// <summary>
/// v3.0.1 (#5/#6): the shared model now carries, beside the smoothed
/// line emission, the RAW gap-split points of every series — Bar,
/// Step and Gauge renderers must consume real measurements, never
/// spline samples. And the gauge's value is the latest COMPLETED
/// measurement: a time-axis point stamped inside the current second
/// is an in-progress bucket (the throughput aggregator's series
/// always ends with one), which is why the 3.0.0 gauge sat at 0.0
/// during live traffic.
/// </summary>
public sealed class ChartPanelRawSegmentsTests
{
    private static ChartSeriesSpec Series(IReadOnlyList<ChartPoint> points) =>
        new("s", "S", "#4E79A7", ChartSeriesKind.Line, points);

    [Fact]
    public void RawSegments_carry_the_actual_points_unsmoothed()
    {
        var points = Enumerable.Range(0, 60)
            .Select(i => new ChartPoint(i, 100 + (i % 7) * 30))
            .ToList();
        var model = ChartPanelModel.Build([Series(points)], new ChartPanelOptions());
        var series = model.Series[0];

        // The smoothed line emission subdivides (many more points)…
        Assert.True(series.Segments.Sum(s => s.Points.Count) > 60);
        // …the raw emission is exactly the source data, in order.
        var raw = series.RawSegments.SelectMany(s => s.Points).ToList();
        Assert.Equal(60, raw.Count);
        Assert.Equal(points.Select(p => (p.X, p.Y!.Value)), raw);
    }

    [Fact]
    public void RawSegments_split_on_the_same_gaps_as_the_line_emission()
    {
        var points = new List<ChartPoint>();
        for (var i = 0; i < 10; i++) points.Add(new ChartPoint(i * 5, 50));
        for (var i = 0; i < 10; i++) points.Add(new ChartPoint(3600 + i * 5, 60));
        var model = ChartPanelModel.Build([Series(points)], new ChartPanelOptions());
        var series = model.Series[0];
        Assert.Equal(series.Segments.Count, series.RawSegments.Count);
        Assert.Equal(2, series.RawSegments.Count);
        Assert.Equal(10, series.RawSegments[0].Points.Count);
        Assert.Equal(10, series.RawSegments[1].Points.Count);
    }

    [Fact]
    public void LatestValue_skips_the_in_progress_second_bucket()
    {
        const long now = 1_800_000_000;
        var points = new List<ChartPoint>
        {
            new(now - 2, 5000),
            new(now - 1, 4321),
            new(now, 0), // the in-progress bucket: not a measurement yet
        };
        var series = ChartPanelModel.Build([Series(points)], new ChartPanelOptions()).Series[0];
        Assert.Equal(4321, ChartPanelModel.LatestValue(series, timeAxis: true, now));
    }

    [Fact]
    public void LatestValue_without_a_time_axis_is_the_last_raw_point()
    {
        var points = new List<ChartPoint> { new(0, 10), new(1, 20), new(2, 4200) };
        var series = ChartPanelModel.Build([Series(points)], new ChartPanelOptions()).Series[0];
        Assert.Equal(4200, ChartPanelModel.LatestValue(series, timeAxis: false, nowUnixSeconds: 2));
    }

    [Fact]
    public void LatestValue_falls_back_when_only_the_in_progress_point_exists()
    {
        const long now = 1_800_000_000;
        var points = new List<ChartPoint> { new(now, 777) };
        var series = ChartPanelModel.Build([Series(points)], new ChartPanelOptions()).Series[0];
        Assert.Equal(777, ChartPanelModel.LatestValue(series, timeAxis: true, now));
    }
}
