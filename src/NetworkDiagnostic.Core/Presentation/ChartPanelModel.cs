namespace NetworkDiagnostic.Core.Presentation;

/// <summary>
/// v3.0.0: THE shared chart presentation model. Desktop (ScottPlot)
/// and web (canvas) renderers both consume this model and nothing
/// else: series identity, segmentation, smoothing, axis ranges and
/// legend entries are decided HERE, once, so the two surfaces cannot
/// diverge. The model emits final render points — renderers stroke
/// exactly what they are given.
///
/// Contract (prompt §2.3):
///  A. Series identity: specs are de-duplicated by Id (first wins,
///     order stable); the legend is derived 1:1 from the surviving
///     series — a series can never appear twice.
///  B. Value integrity: smoothing is range-clamped to the segment's
///     own data range, and every emitted point is clamped to the
///     axis range, so no rendered value can overshoot the data or
///     escape the plot.
///  C. Gaps: a null Y or an interval &gt; 3× the median interval is a
///     genuine break — segments never span a gap, and smoothing never
///     bridges one.
/// </summary>
public enum ChartSeriesKind
{
    Line,
    Area,
    Band,
}

/// <summary>One source point. A null <see cref="Y"/> is an explicit gap.</summary>
public readonly record struct ChartPoint(double X, double? Y);

/// <summary>A series as supplied by a page adapter (presentation layer).</summary>
public sealed record ChartSeriesSpec(
    string Id,
    string Title,
    string ColorHex,
    ChartSeriesKind Kind,
    IReadOnlyList<ChartPoint> Points,
    IReadOnlyList<ChartPoint>? BandMin = null,
    IReadOnlyList<ChartPoint>? BandMax = null,
    string? Unit = null);

/// <summary>Build-time options shared by every chart host.</summary>
public sealed record ChartPanelOptions(
    bool NonNegativeY = false,
    bool AllowSmoothing = true,
    double? FixedYMax = null,
    double? Threshold = null,
    string? ThresholdTitle = null,
    IReadOnlyList<ChartMarker>? Markers = null,
    IReadOnlyList<string>? Categories = null);

/// <summary>A vertical event marker on the time axis (e.g. a disconnect).</summary>
public sealed record ChartMarker(double X, string Label);

/// <summary>One unbroken run of render points (post-smoothing, post-clamp).</summary>
public sealed record ChartSegment(
    IReadOnlyList<(double X, double Y)> Points,
    IReadOnlyList<(double X, double Y)>? BandMinPoints = null,
    IReadOnlyList<(double X, double Y)>? BandMaxPoints = null,
    bool Smoothed = false);

/// <summary>A series ready to render: identity + its segments.</summary>
/// <param name="Segments">Final line/area emission: gap-split and, where
/// the regularity gate allows, smoothed (every Y clamped to the source
/// range — §2.3B). Line and Area renderers draw exactly these.</param>
/// <param name="RawSegments">v3.0.1: the SAME gap-split runs emitted
/// WITHOUT smoothing — the series' actual data points. Bar, Step and
/// Gauge renderers (and the cursor readout) consume these: a bar or a
/// gauge value must be a real measurement, never a spline sample —
/// the 3.0.0 kind-switch defects (gauge reading the in-progress
/// bucket's spline tail, bars drawn at fractional spline positions)
/// came from feeding those renderers the smoothed emission.</param>
public sealed record ChartRenderSeries(
    string Id,
    string Title,
    string ColorHex,
    ChartSeriesKind Kind,
    string? Unit,
    IReadOnlyList<ChartSegment> Segments,
    IReadOnlyList<ChartSegment> RawSegments);

/// <summary>One legend entry — exactly one per render series, by construction.</summary>
public sealed record ChartLegendEntry(string SeriesId, string Title, string ColorHex, bool IsThreshold = false);

/// <summary>The built chart: render series, legend, axis ranges, empty state.</summary>
public sealed record ChartPanelModel(
    IReadOnlyList<ChartRenderSeries> Series,
    IReadOnlyList<ChartLegendEntry> Legend,
    double XMin,
    double XMax,
    double YMin,
    double YMax,
    bool IsEmpty)
{
    /// <summary>Optional threshold line value (drawn dashed, listed once in the legend).</summary>
    public double? Threshold { get; init; }

    /// <summary>Optional vertical event markers (disconnects etc.).</summary>
    public IReadOnlyList<ChartMarker> Markers { get; init; } = [];

    /// <summary>Category labels when the X axis is categorical (bars); X values are then indices.</summary>
    public IReadOnlyList<string>? Categories { get; init; }

    /// <summary>Gap rule (§2.3C): an interval wider than this multiple of the median interval is a break.</summary>
    public const double GapFactor = 3.0;

    /// <summary>Smoothing gate: the sampling-interval coefficient of variation must not exceed this.</summary>
    public const double MaxRegularityCv = 0.25;

    /// <summary>Smoothing gate: a segment needs at least this many points.</summary>
    public const int MinSmoothPoints = 4;

    private const int SmoothSubdivisions = 8;

    public static ChartPanelModel Build(IReadOnlyList<ChartSeriesSpec> specs, ChartPanelOptions? options = null)
    {
        options ??= new ChartPanelOptions();

        // §2.3A — identity first: de-duplicate by Id, first wins, order stable.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<ChartSeriesSpec>();
        foreach (var spec in specs)
            if (seen.Add(spec.Id))
                unique.Add(spec);

        var series = new List<ChartRenderSeries>(unique.Count);
        var legend = new List<ChartLegendEntry>(unique.Count);
        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;

        foreach (var spec in unique)
        {
            foreach (var p in spec.Points)
            {
                if (p.Y is not { } y) continue;
                if (p.X < xMin) xMin = p.X;
                if (p.X > xMax) xMax = p.X;
                if (y < yMin) yMin = y;
                if (y > yMax) yMax = y;
            }
            if (spec.Kind == ChartSeriesKind.Band)
            {
                foreach (var list in new[] { spec.BandMin, spec.BandMax })
                {
                    if (list is null) continue;
                    foreach (var p in list)
                    {
                        if (p.Y is not { } y) continue;
                        if (y < yMin) yMin = y;
                        if (y > yMax) yMax = y;
                    }
                }
            }
        }

        var hasData = !double.IsPositiveInfinity(yMin);
        double axisYMin = 0, axisYMax = 1;
        if (hasData)
        {
            var range = yMax - yMin;
            var pad = range > 0 ? range * 0.08 : Math.Max(0.5, Math.Abs(yMax) * 0.08);
            axisYMin = yMin - pad;
            axisYMax = yMax + pad;
            if (options.NonNegativeY && yMin >= 0) axisYMin = 0;
            if (options.FixedYMax is { } fixedMax) axisYMax = fixedMax;
            if (axisYMax <= axisYMin) axisYMax = axisYMin + 1;
        }
        var axisXMin = hasData ? xMin : 0;
        var axisXMax = hasData ? xMax : 1;
        if (axisXMax <= axisXMin) axisXMax = axisXMin + 1;

        foreach (var spec in unique)
        {
            var (segments, rawSegments) = BuildSegments(spec, options, axisYMin, axisYMax);
            series.Add(new ChartRenderSeries(spec.Id, spec.Title, spec.ColorHex, spec.Kind, spec.Unit, segments, rawSegments));
            legend.Add(new ChartLegendEntry(spec.Id, spec.Title, spec.ColorHex));
        }
        if (options.Threshold is { } threshold)
            legend.Add(new ChartLegendEntry("__threshold", options.ThresholdTitle ?? "Threshold", "#D95757", IsThreshold: true));

        return new ChartPanelModel(series, legend, axisXMin, axisXMax, axisYMin, axisYMax, !hasData)
        {
            Threshold = options.Threshold,
            Markers = options.Markers ?? [],
            Categories = options.Categories,
        };
    }

    private static (List<ChartSegment> Segments, List<ChartSegment> RawSegments) BuildSegments(
        ChartSeriesSpec spec, ChartPanelOptions options, double axisYMin, double axisYMax)
    {
        var runs = SplitRuns(spec.Points);
        var segments = new List<ChartSegment>(runs.Count);
        var rawSegments = new List<ChartSegment>(runs.Count);
        foreach (var run in runs)
        {
            var smoothed = options.AllowSmoothing && ShouldSmooth(run);
            var points = EmitPoints(run, smoothed, axisYMin, axisYMax);
            IReadOnlyList<(double X, double Y)>? bandMin = null, bandMax = null;
            if (spec.Kind == ChartSeriesKind.Band && spec.BandMin is not null && spec.BandMax is not null)
            {
                bandMin = EmitBandLine(spec.BandMin, run, axisYMin, axisYMax);
                bandMax = EmitBandLine(spec.BandMax, run, axisYMin, axisYMax);
            }
            segments.Add(new ChartSegment(points, bandMin, bandMax, smoothed));
            rawSegments.Add(new ChartSegment(EmitPoints(run, false, axisYMin, axisYMax), Smoothed: false));
        }
        return (segments, rawSegments);
    }

    /// <summary>
    /// v3.0.1: the value a Gauge rendering of <paramref name="series"/>
    /// must show — the series' latest COMPLETED measurement, from the
    /// raw (unsmoothed) points. On a time axis, a point stamped inside
    /// the current wall-clock second is an in-progress bucket (the
    /// throughput aggregator's per-second series always ends with
    /// one): it is not a measurement yet, and reading it made the
    /// 3.0.0 gauge sit at 0.0 during live traffic. Points from earlier
    /// seconds are complete by construction. Falls back to the latest
    /// point overall when nothing earlier exists.
    /// </summary>
    public static double? LatestValue(ChartRenderSeries series, bool timeAxis, long nowUnixSeconds)
    {
        (double X, double Y)? latest = null;
        (double X, double Y)? latestCompleted = null;
        foreach (var segment in series.RawSegments)
        {
            foreach (var p in segment.Points)
            {
                latest = p;
                if (!timeAxis || p.X < nowUnixSeconds) latestCompleted = p;
            }
        }
        return (latestCompleted ?? latest)?.Y;
    }

    /// <summary>Splits source points into runs: null Y breaks, and so does a &gt; 3× median interval.</summary>
    private static List<List<(double X, double Y)>> SplitRuns(IReadOnlyList<ChartPoint> points)
    {
        var runs = new List<List<(double X, double Y)>>();
        // Intervals between consecutive SOLID points (a null between two
        // solid points widens their interval, which is what we want).
        var intervals = new List<double>();
        double? lastX = null;
        foreach (var p in points)
        {
            if (p.Y is null) continue;
            if (lastX is { } lx && p.X - lx > 0) intervals.Add(p.X - lx);
            lastX = p.X;
        }
        var median = intervals.Count == 0 ? 0 : Median(intervals);
        var gapThreshold = median > 0 ? median * GapFactor : double.PositiveInfinity;

        var current = new List<(double X, double Y)>();
        foreach (var p in points)
        {
            if (p.Y is not { } y)
            {
                if (current.Count > 0) { runs.Add(current); current = []; }
                continue;
            }
            if (current.Count > 0 && p.X - current[^1].X > gapThreshold)
            {
                runs.Add(current);
                current = [];
            }
            current.Add((p.X, y));
        }
        if (current.Count > 0) runs.Add(current);
        return runs;
    }

    private static bool ShouldSmooth(List<(double X, double Y)> run)
    {
        if (run.Count < MinSmoothPoints) return false;
        var intervals = new List<double>(run.Count - 1);
        for (var i = 1; i < run.Count; i++)
        {
            var dx = run[i].X - run[i - 1].X;
            if (dx <= 0) return false;
            intervals.Add(dx);
        }
        var mean = intervals.Average();
        if (mean <= 0) return false;
        var variance = intervals.Sum(d => (d - mean) * (d - mean)) / intervals.Count;
        return Math.Sqrt(variance) / mean <= MaxRegularityCv;
    }

    /// <summary>
    /// Emits the final polyline for one run. When smoothing, a
    /// Catmull-Rom spline is sampled — and EVERY emitted Y is clamped
    /// first to the run's own data range (§2.3B: smoothing may never
    /// overshoot the source data), then to the axis range.
    /// </summary>
    private static IReadOnlyList<(double X, double Y)> EmitPoints(List<(double X, double Y)> run, bool smooth, double axisYMin, double axisYMax)
    {
        var segMin = run.Min(p => p.Y);
        var segMax = run.Max(p => p.Y);
        double Clamp(double y) => Math.Clamp(Math.Clamp(y, segMin, segMax), axisYMin, axisYMax);

        if (!smooth || run.Count < 2)
            return run.Select(p => (p.X, Clamp(p.Y))).ToList();

        var outp = new List<(double X, double Y)>(run.Count * SmoothSubdivisions);
        for (var i = 0; i < run.Count - 1; i++)
        {
            var p1 = run[i];
            var p2 = run[i + 1];
            var p0 = i > 0 ? run[i - 1] : p1;
            var p3 = i + 2 < run.Count ? run[i + 2] : p2;
            for (var s = 0; s < SmoothSubdivisions; s++)
            {
                var t = (double)s / SmoothSubdivisions;
                var t2 = t * t;
                var t3 = t2 * t;
                var y = 0.5 * (2 * p1.Y
                    + (-p0.Y + p2.Y) * t
                    + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2
                    + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
                outp.Add((p1.X + (p2.X - p1.X) * t, Clamp(y)));
            }
        }
        outp.Add((run[^1].X, Clamp(run[^1].Y)));
        return outp;
    }

    /// <summary>Band edges follow the avg run's X window, straight (never smoothed), clamped like the line.</summary>
    private static List<(double X, double Y)> EmitBandLine(
        IReadOnlyList<ChartPoint> band, List<(double X, double Y)> run, double axisYMin, double axisYMax)
    {
        var from = run[0].X;
        var to = run[^1].X;
        return band
            .Where(p => p.Y is not null && p.X >= from && p.X <= to)
            .Select(p => (p.X, Math.Clamp(p.Y!.Value, axisYMin, axisYMax)))
            .ToList();
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
