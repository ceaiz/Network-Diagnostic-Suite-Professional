using NetworkDiagnostic.Core.Presentation;
using Xunit;

namespace UnitTests;

/// <summary>
/// v3.0.0 (prompt §2.3): the shared ChartPanel model's invariant
/// tests. These pin the exact defects that shipped in 2.9.0–2.9.2:
/// duplicated legend entries (A), smoothing overshoot out of the
/// data range and plot (B), lines drawn across gaps (C), overlapping
/// axis labels (D), colliding donut labels (E) and a gauge arc
/// escaping its frame (F).
/// </summary>
public sealed class ChartPanelModelTests
{
    private static ChartSeriesSpec Line(string id, string title, params (double X, double? Y)[] points)
        => new(id, title, "#5B9BD5", ChartSeriesKind.Line,
            points.Select(p => new ChartPoint(p.X, p.Y)).ToList());

    // ── A. Series identity and legend integrity ─────────────────────

    [Fact]
    public void Duplicate_series_ids_collapse_to_one_legend_entry()
    {
        var model = ChartPanelModel.Build(new[]
        {
            Line("lat", "Latency", (0, 10.0), (1, 11.0)),
            Line("lat", "Latency (again)", (0, 12.0), (1, 13.0)),
            Line("loss", "Loss", (0, 1.0), (1, 2.0)),
        });
        Assert.Equal(2, model.Series.Count);
        Assert.Equal(2, model.Legend.Count);
        Assert.Equal(["lat", "loss"], model.Legend.Select(e => e.SeriesId).ToArray());
        Assert.Equal("Latency", model.Legend[0].Title); // first wins
    }

    [Fact]
    public void Repeated_builds_are_deterministic()
    {
        var specs = new[]
        {
            Line("a", "A", (0, 1.0), (1, 2.0), (2, 3.0), (3, 4.0)),
            Line("b", "B", (0, 4.0), (1, 3.0), (2, 2.0), (3, 1.0)),
        };
        var first = ChartPanelModel.Build(specs);
        var second = ChartPanelModel.Build(specs);
        Assert.Equal(first.Legend.Select(e => e.SeriesId), second.Legend.Select(e => e.SeriesId));
        Assert.Equal(
            first.Series[0].Segments[0].Points,
            second.Series[0].Segments[0].Points);
    }

    // ── B. Value integrity and clipping ─────────────────────────────

    [Fact]
    public void Smoothing_never_overshoots_the_data_range()
    {
        // A single spike: an unclamped spline rings below 0 and above 100.
        var points = Enumerable.Range(0, 13)
            .Select(i => (X: (double)i, Y: (double?)(i == 6 ? 100.0 : 0.0)))
            .ToArray();
        var model = ChartPanelModel.Build(new[] { Line("s", "S", points) },
            new ChartPanelOptions(NonNegativeY: true));
        var series = Assert.Single(model.Series);
        Assert.True(series.Segments[0].Smoothed);
        foreach (var seg in series.Segments)
            foreach (var (_, y) in seg.Points)
            {
                Assert.InRange(y, 0, 100);
                Assert.InRange(y, model.YMin, model.YMax);
            }
        Assert.Equal(0, model.YMin); // non-negative axis floors at 0
    }

    [Fact]
    public void Every_emitted_point_respects_the_axis_range()
    {
        var model = ChartPanelModel.Build(new[]
        {
            Line("s", "S", (0, 5.0), (1, 50.0), (2, 5.0), (3, 50.0), (4, 5.0), (5, 50.0)),
        }, new ChartPanelOptions(FixedYMax: 100));
        Assert.Equal(100, model.YMax);
        foreach (var seg in model.Series[0].Segments)
            foreach (var (_, y) in seg.Points)
                Assert.InRange(y, model.YMin, model.YMax);
    }

    // ── C. Data gaps ────────────────────────────────────────────────

    [Fact]
    public void Null_points_and_wide_intervals_break_segments()
    {
        var withNull = ChartPanelModel.Build(new[]
        {
            Line("s", "S", (0, 1.0), (1, 2.0), (2, null), (3, 3.0), (4, 4.0)),
        });
        Assert.Equal(2, withNull.Series[0].Segments.Count);

        // 5 s cadence with a one-hour hole: two segments, none spanning it.
        var pts = new List<(double, double?)>();
        for (var i = 0; i < 10; i++) pts.Add((i * 5, 10.0));
        for (var i = 0; i < 10; i++) pts.Add((3600 + i * 5, 12.0));
        var holed = ChartPanelModel.Build(new[] { Line("s", "S", pts.ToArray()) });
        var segs = holed.Series[0].Segments;
        Assert.Equal(2, segs.Count);
        Assert.True(segs[0].Points.Max(p => p.X) < 3600);
        Assert.True(segs[1].Points.Min(p => p.X) >= 3600);
    }

    [Fact]
    public void Smoothing_never_bridges_a_gap()
    {
        var pts = new List<(double, double?)>();
        for (var i = 0; i < 8; i++) pts.Add((i, 10.0 + i));
        for (var i = 0; i < 8; i++) pts.Add((100 + i, 20.0 + i));
        var model = ChartPanelModel.Build(new[] { Line("s", "S", pts.ToArray()) });
        foreach (var seg in model.Series[0].Segments)
        {
            var xs = seg.Points.Select(p => p.X).ToList();
            Assert.True(xs.Max() - xs.Min() < 50, "a segment spans the gap");
        }
    }

    // ── D. Axis-label readability ───────────────────────────────────

    [Fact]
    public void Crowded_ip_labels_get_a_non_overlapping_plan()
    {
        var labels = Enumerable.Range(1, 24).Select(i => $"192.168.1.{i}").ToList();
        var plan = AxisLabelLayout.Plan(labels, availableWidth: 380, charWidthPx: 7);
        // Visible labels are granted slots at least as wide as their footprint.
        var footprint = plan.Rotate ? 7 * 1.5 + 4 : labels.Max(l => l.Length) * 7 + 4;
        Assert.True(plan.SlotWidth >= footprint - 0.001,
            $"slot {plan.SlotWidth} < footprint {footprint}");
        Assert.True(plan.Step >= 2 || plan.Rotate);
        // Visible indices strictly increase and stay in range.
        Assert.Equal(plan.VisibleIndices.OrderBy(i => i), plan.VisibleIndices);
        Assert.All(plan.VisibleIndices, i => Assert.InRange(i, 0, labels.Count - 1));
    }

    [Fact]
    public void Roomy_labels_stay_flat_and_complete()
    {
        var plan = AxisLabelLayout.Plan(["a", "b", "c"], availableWidth: 600, charWidthPx: 7);
        Assert.Equal(1, plan.Step);
        Assert.False(plan.Rotate);
        Assert.Equal(3, plan.VisibleIndices.Count);
    }

    // ── E. Donut label collisions ───────────────────────────────────

    [Fact]
    public void Donut_anchors_never_collide()
    {
        var slices = new[]
        {
            new DonutSlice("Http", 0.46), new DonutSlice("Tcp", 0.44), new DonutSlice("Udp", 0.10),
        };
        var (mode, anchors) = DonutLabelLayout.Plan(slices, 220, 220);
        Assert.Equal(DonutLabelMode.Direct, mode);
        for (var i = 0; i < anchors.Count; i++)
            for (var j = i + 1; j < anchors.Count; j++)
            {
                var d = Math.Sqrt(
                    Math.Pow(anchors[i].X - anchors[j].X, 2) +
                    Math.Pow(anchors[i].Y - anchors[j].Y, 2));
                Assert.True(d >= 18 - 0.001, $"anchors {i}/{j} are {d:0.0} px apart");
            }
    }

    [Fact]
    public void Crowded_or_tiny_donuts_fall_back_to_a_legend()
    {
        // 30 slices cannot fit a 200 px label circle at 18 px separation
        // (needs 30 × 12.3° > 360°): the legend takes over.
        var many = Enumerable.Range(0, 30).Select(i => new DonutSlice($"S{i}", 1.0 / 30)).ToList();
        Assert.Equal(DonutLabelMode.Legend, DonutLabelLayout.Plan(many, 200, 200).Mode);
        Assert.Equal(DonutLabelMode.Legend, DonutLabelLayout.Plan(
            [new DonutSlice("A", 0.5), new DonutSlice("B", 0.5)], 120, 120).Mode);
    }

    [Fact]
    public void Clustered_donut_slices_are_spread_not_stacked()
    {
        // One dominant slice + five 2% slices clustered together: their
        // natural anchors would sit ~7° apart (colliding); the layout
        // spreads them along the circle instead.
        var slices = new List<DonutSlice> { new("Tcp", 0.90) };
        for (var i = 0; i < 5; i++) slices.Add(new DonutSlice($"S{i}", 0.02));
        var (mode, anchors) = DonutLabelLayout.Plan(slices, 260, 260);
        Assert.Equal(DonutLabelMode.Direct, mode);
        for (var i = 0; i < anchors.Count; i++)
            for (var j = i + 1; j < anchors.Count; j++)
            {
                var d = Math.Sqrt(
                    Math.Pow(anchors[i].X - anchors[j].X, 2) +
                    Math.Pow(anchors[i].Y - anchors[j].Y, 2));
                Assert.True(d >= 18 - 0.001, $"anchors {i}/{j} are {d:0.0} px apart");
            }
    }

    // ── F. Gauge geometry ───────────────────────────────────────────

    [Theory]
    [InlineData(800, 190, 17)]
    [InlineData(360, 170, 17)]
    [InlineData(300, 140, 12)]
    [InlineData(1200, 190, 17)]
    [InlineData(200, 120, 10)]
    [InlineData(640, 480, 20)]
    public void Gauge_arc_box_is_fully_inside_the_frame(double w, double h, double stroke)
    {
        var arc = GaugeModel.Compute(w, h, stroke);
        Assert.True(arc.Radius > 0);
        Assert.True(arc.BoxX >= 0, $"BoxX {arc.BoxX}");
        Assert.True(arc.BoxY >= 0, $"BoxY {arc.BoxY}");
        Assert.True(arc.BoxRight <= w + 0.001, $"BoxRight {arc.BoxRight} > {w}");
        Assert.True(arc.BoxBottom <= h + 0.001, $"BoxBottom {arc.BoxBottom} > {h}");
        // The value position (centre) is inside the frame too.
        Assert.InRange(arc.CenterX, 0, w);
        Assert.InRange(arc.CenterY, 0, h);
    }

    [Fact]
    public void Gauge_values_are_clamped_to_the_scale()
    {
        Assert.Equal(1.0, GaugeModel.Fraction(188.5, 0, 100));
        Assert.Equal(0.0, GaugeModel.Fraction(-3, 0, 100));
        Assert.Equal(0.5, GaugeModel.Fraction(50, 0, 100));
    }

    // ── Empty state ─────────────────────────────────────────────────

    [Fact]
    public void No_data_is_an_empty_model_not_invented_geometry()
    {
        var model = ChartPanelModel.Build(new[] { Line("s", "S", (0, null), (1, null)) });
        Assert.True(model.IsEmpty);
        Assert.Empty(model.Series[0].Segments);
        Assert.Single(model.Legend); // identity survives; geometry does not appear
    }
}
