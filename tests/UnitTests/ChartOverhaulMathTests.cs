using NetworkDiagnostic.Core.Statistics;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.8.0 Part D: the shared chart mathematics (Core) behind the desktop
/// and web chart overhaul — min/avg/max banding, Catmull-Rom smoothing,
/// range filtering, hour-of-day heatmap aggregation, sparkline
/// normalization, the unified-crosshair lookup and threshold-crossing
/// event markers. The web canvas code mirrors these algorithms; these
/// tests pin the reference behaviour.
/// </summary>
public sealed class ChartOverhaulMathTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);

    private static List<ChartPoint> Series(params double[] values) =>
        [.. values.Select((v, i) => new ChartPoint(T0.AddSeconds(i * 10), v))];

    [Fact]
    public void BucketBand_ComputesMinAvgMaxPerBucket()
    {
        var band = ChartSeriesMath.BucketBand(Series(10, 30, 20, 40, 0, 50), bucketCount: 2);
        Assert.Equal(2, band.Count);
        Assert.Equal(10, band[0].Min);
        Assert.Equal(30, band[0].Max);
        Assert.Equal(20, band[0].Avg);
        Assert.Equal(0, band[1].Min);
        Assert.Equal(50, band[1].Max);
    }

    [Fact]
    public void BucketBand_FewerPointsThanBuckets_ReturnsIdentityBand()
    {
        var band = ChartSeriesMath.BucketBand(Series(5, 9), bucketCount: 60);
        Assert.Equal(2, band.Count);
        Assert.All(band, b => Assert.Equal(b.Min, b.Max));
    }

    [Fact]
    public void Smooth_PassesThroughEveryInputPointAndAddsPoints()
    {
        var input = Series(0, 10, 0, 10, 0);
        var smoothed = ChartSeriesMath.Smooth(input, subdivisions: 3);
        Assert.True(smoothed.Count > input.Count);
        foreach (var p in input) Assert.Contains(p, smoothed);
        // The curve stays finite everywhere (no NaN from the spline).
        Assert.All(smoothed, p => Assert.True(double.IsFinite(p.Value)));
    }

    [Fact]
    public void FilterRange_KeepsOnlyTheWindowEndingAtTheNewestPoint()
    {
        var points = new List<ChartPoint>();
        for (var i = 0; i < 20; i++) points.Add(new ChartPoint(T0.AddMinutes(i), i));
        var five = ChartSeriesMath.FilterRange(points, ChartRange.FiveMinutes);
        Assert.All(five, p => Assert.True(p.Time >= T0.AddMinutes(14)));
        Assert.Equal(points.Count, ChartSeriesMath.FilterRange(points, ChartRange.All).Count);
    }

    [Fact]
    public void Heatmap_AggregatesByLocalDayAndHour()
    {
        // Built from LOCAL wall-clock times so the expected day/hour cells
        // hold on any machine timezone (the heatmap is a wall-clock view).
        var day1 = new DateTimeOffset(new DateTime(2026, 11, 25, 9, 30, 0, DateTimeKind.Local));
        var day2 = new DateTimeOffset(new DateTime(2026, 11, 26, 9, 15, 0, DateTimeKind.Local));
        var points = new List<ChartPoint>
        {
            new(day1, 100), new(day1.AddHours(1), 50), new(day2, 200)
        };
        var (values, labels) = ChartSeriesMath.Heatmap(points, days: 7);
        Assert.Equal(2, labels.Count);
        Assert.Equal("11-25", labels[0]);
        Assert.Equal("11-26", labels[1]);
        Assert.Equal(100, values[0, 9]);
        Assert.Equal(50, values[0, 10]);
        Assert.Equal(200, values[1, 9]);
        Assert.Equal(0, values[1, 10]);
    }

    [Fact]
    public void Sparkline_NormalizesIntoTheBoxWithInvertedY()
    {
        var pts = ChartSeriesMath.Sparkline([0, 5, 10], width: 60, height: 20, pad: 2);
        Assert.Equal(3, pts.Count);
        Assert.Equal(0, pts[0].X);
        Assert.Equal(60, pts[^1].X);
        // Highest value gets the SMALLEST y (y-down coordinate systems).
        Assert.True(pts[^1].Y < pts[0].Y);
        Assert.All(pts, p => Assert.InRange(p.Y, 2, 18));
    }

    [Fact]
    public void CrosshairValues_ReturnsTheNearestPointOfEverySeries()
    {
        var a = Series(1, 2, 3);
        var b = Series(7, 8);
        var at = T0.AddSeconds(11);
        var values = ChartSeriesMath.CrosshairValues([("A", a), ("B", b)], at);
        Assert.Equal(2, values.Count);
        Assert.Equal(2, values[0].Point.Value);
        Assert.Equal(8, values[1].Point.Value);
    }

    [Fact]
    public void ThresholdCrossings_OneMarkerPerUpwardCrossing()
    {
        var crossings = ChartSeriesMath.ThresholdCrossings(Series(10, 120, 130, 20, 150, 90), threshold: 100);
        Assert.Equal(2, crossings.Count);
        Assert.Equal(T0.AddSeconds(10), crossings[0]);
        Assert.Equal(T0.AddSeconds(40), crossings[1]);
    }

    [Fact]
    public void Palette_SeriesAndZoneColoursAreStable()
    {
        Assert.Equal("#5B9BD5", ChartPalette.SeriesHexAt(0));
        Assert.Equal(ChartPalette.SeriesHexAt(0), ChartPalette.SeriesHexAt(6));
        Assert.Equal(ChartPalette.GoodHex, ChartPalette.ZoneHex(0.1));
        Assert.Equal(ChartPalette.WarnHex, ChartPalette.ZoneHex(0.7));
        Assert.Equal(ChartPalette.BadHex, ChartPalette.ZoneHex(0.95));
    }
}
