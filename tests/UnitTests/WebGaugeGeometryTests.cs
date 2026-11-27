using Xunit;

namespace NetworkDiagnostic.UnitTests;

/// <summary>
/// v2.9.1 (Item 3): the web dashboard gauge geometry. The pre-2.9.1
/// drawGauge bounded the radius by the canvas's FULL height
/// (min(w/2 − 16, h − 44)) around cy = h/2 + 16: at the gauge's real
/// 800×190 frame the stroked arc's bounding box was y ∈ [−43.5, 222.7]
/// in a 190 px frame — the canvas showed only the arc's left/right
/// edge slivers (the owner's screenshot). These tests mirror the
/// shipped JS math (DashboardAssets.gaugeGeometry) in C# and assert
/// the stroked arc bounding box stays inside the frame at the
/// required values 0, ~50, ~97, 100 across realistic frame sizes; a
/// GuiAsset test pins the JS to the same formula so the mirror cannot
/// silently drift from the page.
/// </summary>
public sealed class WebGaugeGeometryTests
{
    private const double LineWidth = 17;

    // Mirror of DashboardAssets.gaugeGeometry(w, h, lw).
    private static (double Cx, double Cy, double R) GaugeGeometry(double w, double h, double lw)
    {
        var pad = lw / 2 + 2;
        var cx = w / 2;
        var cy = Math.Round(h / 2 + 10);
        var r = Math.Max(8, Math.Min(Math.Min(cx - pad, cy - pad), (h - pad - cy) * Math.Sqrt(2)));
        return (cx, cy, r);
    }

    // Stroked bounding box of the arc swept from 135° by `frac` of the
    // 270° sweep (canvas coordinates: y down, angles clockwise), found
    // by dense sampling plus the stroke half-width on every side.
    private static (double X0, double Y0, double X1, double Y1) ArcBounds(
        double cx, double cy, double r, double frac, double lw)
    {
        var a0 = Math.PI * 0.75;
        var sweep = Math.PI * 1.5 * frac;
        var (x0, y0, x1, y1) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var i = 0; i <= 720; i++)
        {
            var a = a0 + sweep * i / 720.0;
            var x = cx + r * Math.Cos(a);
            var y = cy + r * Math.Sin(a);
            x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
            y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
        }
        return (x0 - lw / 2, y0 - lw / 2, x1 + lw / 2, y1 + lw / 2);
    }

    public static TheoryData<double, double> Frames => new()
    {
        { 800, 190 },   // the gauge card's real frame
        { 360, 170 },   // narrow / phone width
        { 1200, 190 },  // wide desktop
        { 300, 140 },   // small tile
    };

    [Theory]
    [MemberData(nameof(Frames))]
    public void GaugeArc_StaysInsideTheFrame_AtAllRequiredValues(double w, double h)
    {
        var (cx, cy, r) = GaugeGeometry(w, h, LineWidth);
        foreach (var frac in new[] { 0.0, 0.5, 0.97, 1.0 })
        {
            // The zone background always draws the full ring; the value
            // arc is a subset of it. Both must fit.
            var ring = ArcBounds(cx, cy, r, 1.0, LineWidth);
            Assert.True(ring.X0 >= 0 && ring.Y0 >= 0 && ring.X1 <= w && ring.Y1 <= h,
                $"full ring escapes {w}x{h} at frac {frac}: [{ring.X0:0.0},{ring.Y0:0.0}]-[{ring.X1:0.0},{ring.Y1:0.0}]");
            var value = ArcBounds(cx, cy, r, Math.Max(frac, 0.004), LineWidth);
            Assert.True(value.X0 >= 0 && value.Y0 >= 0 && value.X1 <= w && value.Y1 <= h,
                $"value arc escapes {w}x{h} at frac {frac}: [{value.X0:0.0},{value.Y0:0.0}]-[{value.X1:0.0},{value.Y1:0.0}]");
            // The value text (baseline cy + 4) and label (cy + 24)
            // baselines must also stay inside the frame.
            Assert.True(cy + 24 <= h, $"label baseline escapes {w}x{h}");
        }
    }

    [Fact]
    public void Pre291Formula_PutTheArcOutsideTheFrame()
    {
        // The defect, pinned numerically: the old radius/centre at the
        // gauge's real frame size.
        const double w = 800, h = 190;
        var cy = h / 2 + 16;
        var r = Math.Min(w / 2 - 16, h - 44);
        Assert.Equal(146, r);
        var bounds = ArcBounds(w / 2, cy, r, 1.0, LineWidth);
        Assert.True(bounds.Y0 < 0, $"old arc top {bounds.Y0:0.0} should be above the frame");
        Assert.True(bounds.Y1 > h, $"old arc bottom {bounds.Y1:0.0} should be below the {h} px frame");
    }
}
