namespace NetworkDiagnostic.Core.Presentation;

/// <summary>
/// v3.0.0 (prompt §2.3D): category-axis label planning. Given the
/// labels and the width actually available, the plan chooses a step
/// (show every Nth label) and rotation so that VISIBLE labels can
/// never overlap: each visible label is granted a slot of
/// step × (availableWidth / count), and the plan only accepts a
/// configuration whose per-label footprint fits its slot. Elided
/// labels remain reachable via tooltips (the renderer sets the full
/// text as the tooltip of every visible label's neighbour range —
/// and always for the datum itself).
/// </summary>
public sealed record AxisLabelPlan(int Step, bool Rotate, IReadOnlyList<int> VisibleIndices)
{
    /// <summary>Horizontal pixels one visible label may occupy under this plan.</summary>
    public double SlotWidth { get; init; }
}

public static class AxisLabelLayout
{
    public static AxisLabelPlan Plan(IReadOnlyList<string> labels, double availableWidth, double charWidthPx, double minGapPx = 4)
    {
        if (labels.Count == 0 || availableWidth <= 0)
            return new AxisLabelPlan(1, false, []) { SlotWidth = Math.Max(0, availableWidth) };

        var slot = availableWidth / labels.Count;
        var maxLabelWidth = labels.Max(l => l.Length) * charWidthPx;

        // Flat first: fits without rotation or stepping?
        if (maxLabelWidth + minGapPx <= slot)
            return new AxisLabelPlan(1, false, AllIndices(labels.Count)) { SlotWidth = slot };

        // Rotation shrinks the footprint to roughly one character column.
        var rotatedFootprint = charWidthPx * 1.5 + minGapPx;
        if (rotatedFootprint <= slot)
            return new AxisLabelPlan(1, true, AllIndices(labels.Count)) { SlotWidth = slot };

        // Step (with rotation — stepped flat labels waste the axis):
        // smallest step whose slot fits the rotated footprint.
        var step = Math.Max(1, (int)Math.Ceiling(rotatedFootprint / slot));
        var visible = new List<int>();
        for (var i = 0; i < labels.Count; i += step) visible.Add(i);
        return new AxisLabelPlan(step, true, visible) { SlotWidth = slot * step };
    }

    private static List<int> AllIndices(int count)
    {
        var all = new List<int>(count);
        for (var i = 0; i < count; i++) all.Add(i);
        return all;
    }
}
