using System.Globalization;

namespace NetworkDiagnostic.Core.Statistics;

/// <summary>One raw chart sample: a timestamp and a value. The chart-math
/// twin of the Visualization project's TimePoint, kept in Core so both the
/// desktop pages and the (UI-free) tests/services share one implementation.</summary>
public readonly record struct ChartPoint(DateTimeOffset Time, double Value);

/// <summary>One bucket of a min/avg/max band (v2.8.0 item 15).</summary>
public readonly record struct BandPoint(DateTimeOffset Time, double Min, double Avg, double Max);

/// <summary>Chart time-range selector values (v2.8.0 item 13): the same
/// four ranges on the desktop ChartView and the web dashboard.</summary>
public enum ChartRange { OneMinute, FiveMinutes, OneHour, TwentyFourHours, All }

public static class ChartRangeExtensions
{
    public static TimeSpan? Window(this ChartRange range) => range switch
    {
        ChartRange.OneMinute => TimeSpan.FromMinutes(1),
        ChartRange.FiveMinutes => TimeSpan.FromMinutes(5),
        ChartRange.OneHour => TimeSpan.FromHours(1),
        ChartRange.TwentyFourHours => TimeSpan.FromHours(24),
        _ => null
    };
}

/// <summary>
/// Pure chart-data mathematics for the v2.8.0 overhaul (Part D), shared by
/// the desktop charts, the WPF sparkline polylines and the unit tests; the
/// web canvas code mirrors these exact algorithms (bucket banding,
/// Catmull-Rom smoothing, hour-of-day heatmap) so both surfaces present
/// the same numbers the same way.
/// </summary>
public static class ChartSeriesMath
{
    /// <summary>
    /// Buckets points into at most <paramref name="bucketCount"/> time
    /// buckets and returns each bucket's min/avg/max (item 15: the latency
    /// band). Bucket time = bucket start. Empty input → empty output;
    /// non-positive bucketCount → one bucket per point (avg = the point).
    /// </summary>
    public static IReadOnlyList<BandPoint> BucketBand(IReadOnlyList<ChartPoint> points, int bucketCount)
    {
        if (points.Count == 0) return [];
        if (bucketCount <= 0 || points.Count <= bucketCount)
            return [.. points.Select(p => new BandPoint(p.Time, p.Value, p.Value, p.Value))];
        var start = points[0].Time;
        var span = points[^1].Time - start;
        if (span <= TimeSpan.Zero)
            return [new BandPoint(start, points.Min(p => p.Value),
                points.Average(p => p.Value), points.Max(p => p.Value))];
        var width = span / bucketCount;
        var buckets = new List<BandPoint>();
        var i = 0;
        for (var b = 0; b < bucketCount && i < points.Count; b++)
        {
            var bucketStart = start + width * b;
            var bucketEnd = start + width * (b + 1);
            double min = double.MaxValue, max = double.MinValue, sum = 0;
            var n = 0;
            while (i < points.Count && (b == bucketCount - 1 || points[i].Time < bucketEnd))
            {
                var v = points[i].Value;
                if (v < min) min = v;
                if (v > max) max = v;
                sum += v; n++; i++;
            }
            if (n > 0) buckets.Add(new BandPoint(bucketStart, min, sum / n, max));
        }
        return buckets;
    }

    /// <summary>
    /// Catmull-Rom spline sampling (item 9 smoothing): returns the input
    /// points with <paramref name="subdivisions"/> interpolated points
    /// inserted between each pair. Endpoints are duplicated for the
    /// tangent computation, so the curve passes through every input point.
    /// Fewer than 3 points, or subdivisions &lt; 1, returns the input.
    /// </summary>
    public static IReadOnlyList<ChartPoint> Smooth(IReadOnlyList<ChartPoint> points, int subdivisions = 4)
    {
        if (points.Count < 3 || subdivisions < 1) return points;
        var result = new List<ChartPoint>(points.Count * subdivisions);
        for (var i = 0; i < points.Count - 1; i++)
        {
            var p0 = points[Math.Max(0, i - 1)];
            var p1 = points[i];
            var p2 = points[i + 1];
            var p3 = points[Math.Min(points.Count - 1, i + 2)];
            result.Add(p1);
            for (var s = 1; s <= subdivisions; s++)
            {
                var t = (double)s / (subdivisions + 1);
                var t2 = t * t;
                var t3 = t2 * t;
                var y = 0.5 * (2 * p1.Value
                    + (-p0.Value + p2.Value) * t
                    + (2 * p0.Value - 5 * p1.Value + 4 * p2.Value - p3.Value) * t2
                    + (-p0.Value + 3 * p1.Value - 3 * p2.Value + p3.Value) * t3);
                var time = p1.Time + (p2.Time - p1.Time) * t;
                result.Add(new ChartPoint(time, y));
            }
        }
        result.Add(points[^1]);
        return result;
    }

    /// <summary>Keeps only the points inside the range window ending at the
    /// newest point (item 13). <see cref="ChartRange.All"/> returns the input.</summary>
    public static IReadOnlyList<ChartPoint> FilterRange(IReadOnlyList<ChartPoint> points, ChartRange range)
    {
        if (points.Count == 0 || range.Window() is not { } window) return points;
        var cutoff = points[^1].Time - window;
        var first = 0;
        while (first < points.Count && points[first].Time < cutoff) first++;
        return first == 0 ? points : [.. points.Skip(first)];
    }

    /// <summary>
    /// Hour-of-day × day heatmap aggregation (item 16): sums point values
    /// into a [day, hour] matrix over the <paramref name="days"/> most
    /// recent local days present in the data (oldest day first), plus the
    /// row labels (local dates). Local time is used because "hour of day"
    /// is a wall-clock concept.
    /// </summary>
    public static (double[,] Values, IReadOnlyList<string> DayLabels) Heatmap(
        IReadOnlyList<ChartPoint> points, int days = 7)
    {
        if (points.Count == 0 || days < 1) return (new double[0, 24], []);
        var byDay = new SortedDictionary<DateOnly, double[]>();
        foreach (var p in points)
        {
            var local = p.Time.LocalDateTime;
            var day = DateOnly.FromDateTime(local);
            if (!byDay.TryGetValue(day, out var hours))
            {
                hours = new double[24];
                byDay[day] = hours;
            }
            hours[local.Hour] += p.Value;
        }
        var kept = byDay.Skip(Math.Max(0, byDay.Count - days)).ToList();
        var values = new double[kept.Count, 24];
        var labels = new List<string>(kept.Count);
        for (var d = 0; d < kept.Count; d++)
        {
            labels.Add(kept[d].Key.ToString("MM-dd", CultureInfo.InvariantCulture));
            for (var h = 0; h < 24; h++) values[d, h] = kept[d].Value[h];
        }
        return (values, labels);
    }

    /// <summary>
    /// Normalizes values into sparkline coordinates in a width×height box
    /// (item 17 grid sparklines): x spreads evenly, y is inverted (SVG/WPF
    /// y-down) and padded so the line never touches the edges. A flat
    /// series renders as a mid-height line.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> Sparkline(
        IReadOnlyList<double> values, double width, double height, double pad = 2)
    {
        if (values.Count == 0) return [];
        if (values.Count == 1) return [(width / 2, height / 2)];
        var min = values.Min();
        var max = values.Max();
        var span = max - min;
        var usable = Math.Max(1, height - pad * 2);
        var result = new List<(double X, double Y)>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            var x = width * i / (values.Count - 1);
            var fraction = span <= 0 ? 0.5 : (values[i] - min) / span;
            var y = pad + usable * (1 - fraction);
            result.Add((x, y));
        }
        return result;
    }

    /// <summary>
    /// Unified-crosshair lookup (item 12): for the anchor timestamp, the
    /// nearest point of EACH series — the desktop tooltip and the web
    /// tooltip both list one row per series from exactly this lookup.
    /// Series are time-ordered; the lookup binary-searches each one.
    /// Returns (label, nearest point) per non-empty series.
    /// </summary>
    public static IReadOnlyList<(string Label, ChartPoint Point)> CrosshairValues(
        IReadOnlyList<(string Label, IReadOnlyList<ChartPoint> Points)> series, DateTimeOffset at)
    {
        var result = new List<(string, ChartPoint)>();
        foreach (var (label, points) in series)
        {
            if (points.Count == 0) continue;
            var lo = 0;
            var hi = points.Count - 1;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (points[mid].Time < at) lo = mid + 1; else hi = mid;
            }
            var best = points[lo];
            if (lo > 0 && at - points[lo - 1].Time < best.Time - at) best = points[lo - 1];
            result.Add((label, best));
        }
        return result;
    }

    /// <summary>
    /// Event markers (item 14): the timestamps where a series crosses
    /// UP through a threshold (spikes) — one marker per crossing, not per
    /// sample above the line. Disconnect markers are the caller's
    /// unreachable samples, passed through the same marker channel.
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> ThresholdCrossings(
        IReadOnlyList<ChartPoint> points, double threshold)
    {
        var result = new List<DateTimeOffset>();
        var above = false;
        foreach (var p in points)
        {
            var isAbove = p.Value >= threshold;
            if (isAbove && !above) result.Add(p.Time);
            above = isAbove;
        }
        return result;
    }
}
