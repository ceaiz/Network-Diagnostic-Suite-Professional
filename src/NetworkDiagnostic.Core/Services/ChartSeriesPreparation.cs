namespace NetworkDiagnostic.Core.Services;

/// <summary>
/// v2.9.2 (Bug 2): how a time series must be prepared before a chart
/// draws it. Up to 2.9.1 the desktop ChartView spline-smoothed EVERY
/// line/area series (ScottPlot Scatter.Smooth, tension 0.5) over the
/// whole point set: over sparse, clustered or irregular timestamps the
/// spline loops, overshoots and dives below zero (visible in the
/// Multi-target latency chart), and a single polyline + gradient fill
/// connected clusters hours apart. The rules here are pure functions of
/// the X values, so they are unit-testable without a plot:
///  - split the series into segments at gaps larger than
///    <see cref="GapFactor"/> × the median sampling interval — lines and
///    fills are drawn per segment, never across a gap;
///  - spline smoothing is allowed only for a segment whose spacing is
///    regular (interval coefficient of variation ≤
///    <see cref="MaxRegularityCv"/>) with at least
///    <see cref="MinSmoothPoints"/> points — everything else draws
///    straight segments, which cannot overshoot.
/// Non-negative quantities (latency, loss, jitter) additionally clamp
/// their values at 0 at the call site via <see cref="ClampNonNegative"/>.
/// </summary>
public static class ChartSeriesPreparation
{
    /// <summary>A gap wider than this multiple of the median interval
    /// breaks the series into separate segments.</summary>
    public const double GapFactor = 3.0;

    /// <summary>Maximum interval coefficient of variation for a segment
    /// to count as regularly sampled.</summary>
    public const double MaxRegularityCv = 0.25;

    /// <summary>Minimum points in a segment before smoothing is even
    /// considered (a spline through 2–3 points is pure invention).</summary>
    public const int MinSmoothPoints = 4;

    /// <summary>Splits ordered X values into index ranges [start, end)
    /// at gaps larger than <see cref="GapFactor"/> × the median interval.
    /// Fewer than 2 points, or a non-positive median interval, yields a
    /// single segment.</summary>
    public static IReadOnlyList<(int Start, int Count)> SplitSegments(IReadOnlyList<double> xs)
    {
        ArgumentNullException.ThrowIfNull(xs);
        if (xs.Count < 2) return [(0, xs.Count)];
        var median = MedianInterval(xs);
        if (median <= 0) return [(0, xs.Count)];
        var limit = GapFactor * median;
        var segments = new List<(int, int)>();
        var start = 0;
        for (var i = 1; i < xs.Count; i++)
        {
            if (xs[i] - xs[i - 1] > limit)
            {
                segments.Add((start, i - start));
                start = i;
            }
        }
        segments.Add((start, xs.Count - start));
        return segments;
    }

    /// <summary>The median of the consecutive X differences.</summary>
    public static double MedianInterval(IReadOnlyList<double> xs)
    {
        ArgumentNullException.ThrowIfNull(xs);
        if (xs.Count < 2) return 0;
        var diffs = new double[xs.Count - 1];
        for (var i = 1; i < xs.Count; i++) diffs[i - 1] = xs[i] - xs[i - 1];
        Array.Sort(diffs);
        var mid = diffs.Length / 2;
        return diffs.Length % 2 == 1 ? diffs[mid] : (diffs[mid - 1] + diffs[mid]) / 2.0;
    }

    /// <summary>True when the X spacing inside [start, start+count) is
    /// regular enough for spline smoothing: at least
    /// <see cref="MinSmoothPoints"/> points and an interval coefficient
    /// of variation ≤ <see cref="MaxRegularityCv"/>.</summary>
    public static bool ShouldSmooth(IReadOnlyList<double> xs, int start, int count)
    {
        ArgumentNullException.ThrowIfNull(xs);
        if (count < MinSmoothPoints) return false;
        var intervals = count - 1;
        double mean = 0;
        for (var i = start + 1; i < start + count; i++) mean += xs[i] - xs[i - 1];
        mean /= intervals;
        if (mean <= 0) return false;
        double variance = 0;
        for (var i = start + 1; i < start + count; i++)
        {
            var d = xs[i] - xs[i - 1] - mean;
            variance += d * d;
        }
        var cv = Math.Sqrt(variance / intervals) / mean;
        return cv <= MaxRegularityCv;
    }

    /// <summary>Clamps every value to ≥ 0 (for latency/loss/jitter
    /// series, where a negative value is a rendering artifact, never
    /// data).</summary>
    public static double[] ClampNonNegative(IReadOnlyList<double> ys)
    {
        ArgumentNullException.ThrowIfNull(ys);
        var result = new double[ys.Count];
        for (var i = 0; i < ys.Count; i++) result[i] = Math.Max(0, ys[i]);
        return result;
    }
}
