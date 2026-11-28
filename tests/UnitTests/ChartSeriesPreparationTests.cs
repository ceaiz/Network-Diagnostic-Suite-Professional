using NetworkDiagnostic.Core.Services;
using Xunit;

namespace UnitTests;

/// <summary>
/// v2.9.2 (Bug 2) regression tests for the chart series preparation
/// rules: gap segmentation (never draw across a sampling gap), the
/// regularity gate for spline smoothing (the old unconditional
/// Smooth=true looped and overshot below zero over sparse/irregular
/// data), and the non-negative clamp for latency/loss/jitter.
/// </summary>
public sealed class ChartSeriesPreparationTests
{
    [Fact]
    public void SplitSegments_RegularSeries_StaysOneSegment()
    {
        var xs = Enumerable.Range(0, 20).Select(i => (double)i * 5).ToArray();
        var segments = ChartSeriesPreparation.SplitSegments(xs);
        Assert.Single(segments);
        Assert.Equal((0, 20), segments[0]);
    }

    [Fact]
    public void SplitSegments_GapOverThreeTimesMedian_Breaks()
    {
        // 5 s cadence, then a 1-hour hole, then 5 s cadence again.
        var xs = new List<double>();
        for (var i = 0; i < 10; i++) xs.Add(i * 5);
        for (var i = 0; i < 10; i++) xs.Add(3600 + i * 5);
        var segments = ChartSeriesPreparation.SplitSegments(xs);
        Assert.Equal(2, segments.Count);
        Assert.Equal((0, 10), segments[0]);
        Assert.Equal((10, 10), segments[1]);
    }

    [Fact]
    public void SplitSegments_TwoClustersHoursApart_NeverConnected()
    {
        var xs = new[] { 0.0, 5, 10, 7200, 7205, 7210 };
        var segments = ChartSeriesPreparation.SplitSegments(xs);
        Assert.Equal(2, segments.Count);
        // No segment spans the gap: every segment lies fully on one side.
        foreach (var (start, count) in segments)
            Assert.True(xs[start + count - 1] - xs[start] < 100);
    }

    [Fact]
    public void ShouldSmooth_RegularDenseSeries_True()
    {
        var xs = Enumerable.Range(0, 30).Select(i => (double)i * 5).ToArray();
        Assert.True(ChartSeriesPreparation.ShouldSmooth(xs, 0, xs.Length));
    }

    [Fact]
    public void ShouldSmooth_IrregularSpacing_False()
    {
        // Clustered timestamps: intervals 1,1,40,1,1,40,... — the spline
        // through these is exactly what produced the loops/overshoot.
        var xs = new[] { 0.0, 1, 2, 42, 43, 44, 84, 85, 86, 126 };
        Assert.False(ChartSeriesPreparation.ShouldSmooth(xs, 0, xs.Length));
    }

    [Fact]
    public void ShouldSmooth_TooFewPoints_False()
    {
        var xs = new[] { 0.0, 5, 10 };
        Assert.False(ChartSeriesPreparation.ShouldSmooth(xs, 0, xs.Length));
    }

    [Fact]
    public void ClampNonNegative_FloorsAtZero_KeepsPositives()
    {
        var clamped = ChartSeriesPreparation.ClampNonNegative([-3.5, 0, 12.25, -0.001]);
        Assert.Equal([0, 0, 12.25, 0], clamped);
    }
}
