namespace NetworkDiagnostic.Core.Presentation;

/// <summary>One donut slice as supplied by a page adapter.</summary>
public sealed record DonutSliceSpec(string Label, double Value, string ColorHex);

/// <summary>A donut slice with its geometry: start/sweep in degrees (0 = east, clockwise, first slice at −90°).</summary>
public sealed record DonutSliceGeometry(string Label, string ColorHex, double Fraction, double StartDeg, double SweepDeg);

/// <summary>
/// v3.0.0: the built donut — slice geometry plus the label plan from
/// <see cref="DonutLabelLayout"/> (direct anchors that cannot collide,
/// or the legend fallback). Both renderers draw exactly this.
/// </summary>
public sealed record DonutModel(
    IReadOnlyList<DonutSliceGeometry> Slices,
    DonutLabelMode LabelMode,
    IReadOnlyList<DonutLabelAnchor> Anchors,
    double Total)
{
    public bool IsEmpty => Total <= 0 || Slices.Count == 0;

    public static DonutModel Build(IReadOnlyList<DonutSliceSpec> specs, double width, double height)
    {
        var total = specs.Sum(s => Math.Max(0, s.Value));
        var slices = new List<DonutSliceGeometry>(specs.Count);
        var acc = -90.0;
        foreach (var s in specs)
        {
            var fraction = total > 0 ? Math.Max(0, s.Value) / total : 0;
            var sweep = fraction * 360.0;
            slices.Add(new DonutSliceGeometry(s.Label, s.ColorHex, fraction, acc, sweep));
            acc += sweep;
        }
        var (mode, anchors) = DonutLabelLayout.Plan(
            specs.Select(s => new DonutSlice(s.Label, total > 0 ? Math.Max(0, s.Value) / total : 0)).ToList(),
            width, height);
        return new DonutModel(slices, mode, anchors, total);
    }
}
