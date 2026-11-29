namespace NetworkDiagnostic.Core.Presentation;

/// <summary>
/// v3.0.0: the gauge's geometry, decided once in the shared model so
/// desktop and web satisfy the same contract (prompt §2.3F). The arc
/// is a 270° sweep with the gap at the bottom. The returned bounding
/// box is the arc's STROKED box (stroke width included) and is inside
/// the frame BY CONSTRUCTION: the radius is bounded by both the
/// horizontal extent (diameter + stroke ≤ width) and the vertical
/// extent (radius + the endpoints' 0.7071·r drop + stroke ≤ height),
/// and the centre is placed so the box is centred in the frame.
/// The regression tests assert containment from these returned
/// numbers at every supported size — the property whose absence let
/// the 2.9.0/2.9.1/2.9.2 gauge defects ship.
/// </summary>
public readonly record struct GaugeArc(
    double CenterX,
    double CenterY,
    double Radius,
    double StartAngleDeg,
    double SweepDeg,
    double BoxX,
    double BoxY,
    double BoxWidth,
    double BoxHeight)
{
    public double BoxRight => BoxX + BoxWidth;
    public double BoxBottom => BoxY + BoxHeight;
}

public static class GaugeModel
{
    /// <summary>Arc start, degrees clockwise from east in screen coordinates (gap centred at the bottom).</summary>
    public const double StartAngleDeg = 135.0;

    /// <summary>Arc sweep in degrees.</summary>
    public const double SweepDeg = 270.0;

    /// <summary>sin/cos of the 45° endpoints: the arc's lowest points sit this fraction of r below centre.</summary>
    private const double EndpointDrop = 0.7071067811865476;

    public static GaugeArc Compute(double width, double height, double strokeWidth)
    {
        var stroke = Math.Max(0, strokeWidth);
        // Horizontal: the stroked diameter must fit.
        var rByWidth = (width - stroke) / 2.0;
        // Vertical: top of arc (r above centre) + endpoint drop (0.7071 r
        // below centre) + stroke must fit.
        var rByHeight = (height - stroke) / (1.0 + EndpointDrop);
        var r = Math.Max(0, Math.Min(rByWidth, rByHeight) - 0.5);

        var cx = width / 2.0;
        // Centre the stroked box vertically: box height = r·(1+drop) + stroke.
        var boxHeight = r * (1.0 + EndpointDrop) + stroke;
        var boxY = Math.Max(0, (height - boxHeight) / 2.0);
        var cy = boxY + stroke / 2.0 + r;
        var boxX = cx - r - stroke / 2.0;

        return new GaugeArc(cx, cy, r, StartAngleDeg, SweepDeg, boxX, boxY, 2 * r + stroke, boxHeight);
    }

    /// <summary>Clamps a gauge value into its scale (a 188.5 reading on a 0–100 gauge renders as 100, not as geometry).</summary>
    public static double ClampValue(double value, double min, double max)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : min;

    /// <summary>The value fraction in [0, 1] after clamping.</summary>
    public static double Fraction(double value, double min, double max)
        => max <= min ? 0 : (ClampValue(value, min, max) - min) / (max - min);
}
