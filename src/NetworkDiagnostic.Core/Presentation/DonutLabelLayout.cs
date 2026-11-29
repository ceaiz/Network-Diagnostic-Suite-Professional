namespace NetworkDiagnostic.Core.Presentation;

/// <summary>
/// v3.0.0 (prompt §2.3E): pie/donut category-label placement that can
/// never collide. Anchors sit on a label circle; if neighbouring
/// anchors would come closer than the minimum separation, they are
/// spread along the circle (order preserved); if the circle cannot
/// hold them all at that separation — or the frame is simply too
/// small — the plan falls back to an external legend and the chart
/// draws NO direct labels (categories stay identifiable via the
/// legend, never via overlapping text).
/// </summary>
public sealed record DonutSlice(string Label, double Fraction);

public enum DonutLabelMode
{
    Direct,
    Legend,
}

public sealed record DonutLabelAnchor(string Label, double X, double Y, double AngleDeg);

public static class DonutLabelLayout
{
    public static (DonutLabelMode Mode, IReadOnlyList<DonutLabelAnchor> Anchors) Plan(
        IReadOnlyList<DonutSlice> slices, double width, double height, double minSeparationPx = 18)
    {
        var size = Math.Min(width, height);
        if (slices.Count == 0 || size < 150)
            return (DonutLabelMode.Legend, []);

        var cx = width / 2.0;
        var cy = height / 2.0;
        var labelRadius = size / 2.0 - 16;
        if (labelRadius <= 0)
            return (DonutLabelMode.Legend, []);

        // Mid-angle per slice (degrees, 0 = east, clockwise in screen coords, starting at -90°).
        var angles = new List<double>(slices.Count);
        var acc = -90.0;
        foreach (var s in slices)
        {
            var sweep = Math.Max(0, s.Fraction) * 360.0;
            angles.Add(acc + sweep / 2.0);
            acc += sweep;
        }

        // Minimum angular separation whose CHORD equals the required
        // pixel separation: chord = 2R·sin(θ/2)  ⇒  θ = 2·asin(sep/2R).
        var minDeg = 2.0 * Math.Asin(Math.Min(1.0, minSeparationPx / (2.0 * labelRadius))) * 180.0 / Math.PI;
        if (minDeg * slices.Count > 360.0)
            return (DonutLabelMode.Legend, []);

        // Spread: walk in angle order, pushing each anchor at least
        // minDeg past its predecessor (order preserved, wrap-aware).
        var order = angles
            .Select((a, i) => (a, i))
            .OrderBy(t => t.a)
            .ToList();
        var spread = order.Select(t => t.a).ToList();
        for (var k = 1; k < spread.Count; k++)
            if (spread[k] - spread[k - 1] < minDeg)
                spread[k] = spread[k - 1] + minDeg;
        // If the spread pushed the last anchor too close to the first
        // (wrapping around), the circle cannot hold them: legend.
        if (spread.Count > 1 && spread[^1] - spread[0] > 360.0 - minDeg)
            return (DonutLabelMode.Legend, []);

        var anchors = new DonutLabelAnchor[slices.Count];
        for (var k = 0; k < order.Count; k++)
        {
            var idx = order[k].i;
            var rad = spread[k] * Math.PI / 180.0;
            anchors[idx] = new DonutLabelAnchor(
                slices[idx].Label,
                cx + labelRadius * Math.Cos(rad),
                cy + labelRadius * Math.Sin(rad),
                spread[k]);
        }
        return (DonutLabelMode.Direct, anchors);
    }
}
