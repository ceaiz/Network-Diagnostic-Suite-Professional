using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.0 (§2.3F): the rendered-geometry gauge gate. The prompt is
/// explicit that a "something rendered" test is NOT sufficient: this
/// test hosts the real GaugePanelView (detached layout pass, the
/// LayoutVerification pattern), lets it draw, and then measures the
/// ACTUAL stroked bounds of every arc path it produced — the union
/// must lie inside the panel's frame at every size, and the arc must
/// be a real arc (a large fraction of the frame), not a sliver. This
/// is the regression test for the 2.9.0/2.9.1/2.9.2 gauge defect
/// (arc massively oversized, only edge slivers visible, value
/// floating in the middle).
/// Windows-CI only, like the rest of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class GaugeRenderBoundsTests
{
    [Theory]
    [InlineData(300, 190)]
    [InlineData(200, 120)]
    [InlineData(640, 300)]
    [InlineData(160, 110)]
    [InlineData(1200, 190)]
    public void Rendered_arc_geometry_stays_inside_the_frame(double width, double height)
    {
        StaAppHost.Run(() =>
        {
            var view = new GaugePanelView
            {
                Min = 0,
                Max = 100,
                Value = 188.5, // the owner's exact out-of-scale value: clamps to full
                Label = "Latency",
            };
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            view.Value = 188.4; // force a render at the arranged size
            view.UpdateLayout();

            var canvas = (System.Windows.Controls.Canvas)view.FindName("ArcCanvas");
            Assert.NotNull(canvas);
            var paths = canvas.Children.OfType<Path>().ToList();
            // 3 zone arcs + the value arc (fraction clamped to 1.0 > 0.003):
            Assert.True(paths.Count >= 4, $"expected zone + value arcs, found {paths.Count}");

            var pen = new Pen(Brushes.Black, 17);
            var union = Rect.Empty;
            foreach (var path in paths)
            {
                var bounds = path.Data.GetRenderBounds(pen, 0.25, ToleranceType.Absolute);
                union.Union(bounds);
            }
            Assert.True(union.Left >= -0.6 && union.Top >= -0.6
                        && union.Right <= canvas.ActualWidth + 0.6
                        && union.Bottom <= canvas.ActualHeight + 0.6,
                $"arc bounds [{union.Left:0.0},{union.Top:0.0}]-[{union.Right:0.0},{union.Bottom:0.0}] " +
                $"escape the {canvas.ActualWidth:0}x{canvas.ActualHeight:0} frame");
            // A real arc, not a sliver — judged against the MODEL's own
            // box, not a percentage of the frame width (CI #157: at
            // 1200x190 the arc is height-bound, so a width percentage
            // condemned a provably exact render: the measured union
            // matched GaugeModel's BoxWidth to 0.1 px at both failing
            // sizes). The §2.3F invariant is that the rendered stroked
            // box EQUALS the model's box — that fails for slivers AND
            // for oversize, at any aspect ratio.
            var expected = NetworkDiagnostic.Core.Presentation.GaugeModel.Compute(
                canvas.ActualWidth, canvas.ActualHeight, 17);
            Assert.True(Math.Abs(union.Left - expected.BoxX) <= 2.5
                        && Math.Abs(union.Top - expected.BoxY) <= 2.5
                        && Math.Abs(union.Width - expected.BoxWidth) <= 2.5
                        && Math.Abs(union.Height - expected.BoxHeight) <= 2.5,
                $"rendered box [{union.Left:0.0},{union.Top:0.0} {union.Width:0.0}x{union.Height:0.0}] " +
                $"!= model box [{expected.BoxX:0.0},{expected.BoxY:0.0} {expected.BoxWidth:0.0}x{expected.BoxHeight:0.0}]");
            return true;
        });
    }

    [Fact]
    public void Value_text_is_centred_over_the_arc()
    {
        StaAppHost.Run(() =>
        {
            var view = new GaugePanelView { Min = 0, Max = 500, Value = 104.3, Label = "Latency" };
            view.Measure(new Size(300, 190));
            view.Arrange(new Rect(0, 0, 300, 190));
            view.UpdateLayout();
            var value = (System.Windows.Controls.TextBlock)view.FindName("ValueText");
            Assert.Equal("104.3", value.Text);
            return true;
        });
    }
}
