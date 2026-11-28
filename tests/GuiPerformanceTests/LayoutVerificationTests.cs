using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetworkDiagnostic.GUI;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.9.1 (Item 4): layout verification for the four targeted desktop
/// layout defects from the owner's 2.9.0 smoke —
///  1. Monitoring header: the title collided with the Interval field
///     and the Start/Pause/Resume/Stop/Export buttons;
///  2. the chart toolbar clipped at its right end ("E...");
///  3. the chart grid's bottom row (gauge + multi-target overlay) and
///     the right rail were cut off by the viewport, unreachable;
///  4. System Status: the "Capture service construction (self-check)"
///     label collided with its OK value.
/// Each page is laid out detached (measure + arrange, no window —
/// see Host) at 1920×1080 and at 1280×720 (the effective layout
/// size a 150% DPI scale produces on a 1920×1080 panel) and the
/// named elements' bounds are asserted.
/// The pages resolve their view models through App.GetService, so the
/// test first installs a real provider into the host App — the same
/// registration path App.OnStartup uses — via the App's private
/// services field.
/// Windows-CI only, like the rest of this project (WPF cannot run in
/// the Linux sandbox).
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class LayoutVerificationTests
{
    private static Rect BoundsOf(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        (T)(root.FindName(name) ?? throw new InvalidOperationException($"element '{name}' not found"));

    private static void Host(Func<FrameworkElement> pageFactory, double width, double height, Action<FrameworkElement> assert)
    {
        StaAppHost.Run(() =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-layout-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            var provider = AppServices.BuildServiceProvider(appData);
            var servicesField = typeof(App).GetField("_services", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("App._services field not found.");
            servicesField.SetValue(Application.Current, provider);
            try
            {
                // The page is constructed INSIDE the STA delegate AND only
                // after the provider is installed: building a
                // FrameworkElement on the xUnit thread throws "The calling
                // thread must be STA" (CI run #143), and constructing it
                // before SetValue makes its constructor's App.GetService
                // calls throw ArgumentNullException 'provider' (CI #144).
                var page = pageFactory();
                // The page is laid out DETACHED — measure + arrange at the
                // target size, never Window.Show(). Presenting a real
                // window on the CI runner wedged the whole
                // GuiPerformanceTests host: runs #144–#146 each sat in
                // the Test step for 30–50 minutes with no result line
                // once a page actually constructed and showed (the runs
                // had to be cancelled). A detached pass runs the same
                // WPF layout system these assertions measure — grid
                // columns, wrapping, scroll extents, actual sizes —
                // without the presentation layer.
                page.Measure(new Size(width, height));
                page.Arrange(new Rect(0, 0, width, height));
                page.UpdateLayout();
                assert(page);
            }
            finally
            {
                servicesField.SetValue(Application.Current, null);
                provider.Dispose();
            }
            return true;
        });
    }

    private static void AssertWithinPage(Rect bounds, double width, double height, string what)
    {
        Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= width + 0.5 && bounds.Bottom <= height + 0.5,
            $"{what} escapes the page: [{bounds.Left:0.0},{bounds.Top:0.0}]-[{bounds.Right:0.0},{bounds.Bottom:0.0}] in {width}x{height}");
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    public void Monitoring_HeaderControlsWrapInsteadOfCollidingWithTheTitle(double width, double height)
    {
        Host(() => new MonitoringPage(), width, height, page =>
        {
            var title = Named<TextBlock>(page, "MonitoringTitle");
            var controls = Named<WrapPanel>(page, "HeaderControls");
            var titleBounds = BoundsOf(title, page);
            var controlsBounds = BoundsOf(controls, page);
            // The title's column and the controls' column never overlap:
            Assert.True(titleBounds.Right <= controlsBounds.Left + 0.5,
                $"title [{titleBounds.Left:0.0}..{titleBounds.Right:0.0}] overlaps controls [{controlsBounds.Left:0.0}..{controlsBounds.Right:0.0}]");
            // …and every control stays inside the page (wrapped, not clipped):
            foreach (var child in controls.Children.OfType<FrameworkElement>())
                AssertWithinPage(BoundsOf(child, page), width, height, $"header control {child.GetType().Name}");
            // The Interval field itself is fully visible:
            var interval = Named<TextBox>(page, "IntervalBox");
            AssertWithinPage(BoundsOf(interval, page), width, height, "Interval field");
            Assert.True(interval.ActualWidth >= 50, "Interval field is squeezed shut");
        });
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    public void Monitoring_ToolbarChildrenStayInsideTheToolbar(double width, double height)
    {
        Host(() => new MonitoringPage(), width, height, page =>
        {
            var toolbar = Named<WrapPanel>(page, "ChartToolbar");
            var toolbarBounds = BoundsOf(toolbar, page);
            AssertWithinPage(toolbarBounds, width, height, "chart toolbar");
            foreach (var child in toolbar.Children.OfType<FrameworkElement>())
            {
                var b = BoundsOf(child, page);
                Assert.True(b.Left >= toolbarBounds.Left - 0.5 && b.Right <= toolbarBounds.Right + 0.5 &&
                            b.Top >= toolbarBounds.Top - 0.5 && b.Bottom <= toolbarBounds.Bottom + 0.5,
                    $"toolbar child {child.GetType().Name} [{b.Left:0.0},{b.Top:0.0}]-[{b.Right:0.0},{b.Bottom:0.0}] escapes toolbar [{toolbarBounds.Left:0.0},{toolbarBounds.Top:0.0}]-[{toolbarBounds.Right:0.0},{toolbarBounds.Bottom:0.0}]");
            }
        });
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    public void Monitoring_GaugeRowIsReachableAndTheRailIsNotClipped(double width, double height)
    {
        Host(() => new MonitoringPage(), width, height, page =>
        {
            var scroll = Named<ScrollViewer>(page, "ChartScroll");
            var grid = Named<Grid>(page, "ChartGrid");
            var gauge = Named<GaugePanelView>(page, "GaugeChart");
            // The gauge sits fully inside the chart grid (no internal
            // overflow past the grid's own bottom)…
            var gaugeInGrid = BoundsOf(gauge, grid);
            Assert.True(gaugeInGrid.Bottom <= grid.ActualHeight + 0.5,
                $"gauge bottom {gaugeInGrid.Bottom:0.0} exceeds chart grid height {grid.ActualHeight:0.0}");
            Assert.True(gauge.ActualHeight >= 100, $"gauge is squeezed to {gauge.ActualHeight:0.0} px");
            // …and it is REACHABLE: either the scroll extent covers
            // its bottom (scrolling can bring it into view) or the
            // viewport already does (the whole grid fits on screen).
            // v3.0.0 (CI #157/#158): the old assertion demanded the
            // extent alone cover the bottom, which is over-strict.
            // A ScrollViewer measures its content with INFINITE
            // height, so the star rows collapse to their minimums
            // and the extent is the minimum sum (895 = 4x220 + 3x5
            // splitters); arrange then grows the stars to the offered
            // height (grid 922 at 1920x1080). No extra layout pass
            // changes the extent — it is a measure-time value. When
            // the viewport is taller than the minimum sum, the grid
            // fits on screen and nothing needs scrolling. The 2.9.0
            // defect this test guards — bottom beyond BOTH extent
            // AND viewport, cut off with no way to reach it — still
            // fails this assertion.
            var reachableLimit = Math.Max(scroll.ExtentHeight, scroll.ViewportHeight);
            Assert.True(gaugeInGrid.Bottom <= reachableLimit + 0.5,
                $"gauge bottom {gaugeInGrid.Bottom:0.0} is unreachable — scroll extent {scroll.ExtentHeight:0.0}, viewport {scroll.ViewportHeight:0.0}");
            // The right rail's grid stays inside the page horizontally:
            var targets = Named<DataGrid>(page, "TargetsGrid");
            var targetsBounds = BoundsOf(targets, page);
            Assert.True(targetsBounds.Left >= -0.5 && targetsBounds.Right <= width + 0.5,
                $"targets grid [{targetsBounds.Left:0.0}..{targetsBounds.Right:0.0}] escapes the {width} px page width");
        });
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    public void Monitoring_TargetGridNameAndHostColumnsNeverCollapse(double width, double height)
    {
        // v2.9.2 (Bug 4): the grid's fixed columns summed to 398 px in a
        // 330 px rail, so the star-sized Name/Host columns collapsed to
        // zero and the two most important columns vanished. They now
        // carry minimums (and the rail is wider); after a real layout
        // pass both must hold at least their minimum width.
        Host(() => new MonitoringPage(), width, height, page =>
        {
            var targets = Named<DataGrid>(page, "TargetsGrid");
            var name = targets.Columns[0];
            var host = targets.Columns[1];
            Assert.True(name.MinWidth >= 90, $"Name column MinWidth is {name.MinWidth}");
            Assert.True(host.MinWidth >= 100, $"Host column MinWidth is {host.MinWidth}");
            Assert.True(name.ActualWidth >= name.MinWidth - 0.5,
                $"Name column laid out at {name.ActualWidth:0.0} px (minimum {name.MinWidth})");
            Assert.True(host.ActualWidth >= host.MinWidth - 0.5,
                $"Host column laid out at {host.ActualWidth:0.0} px (minimum {host.MinWidth})");
        });
    }

    [Fact]
    public void Monitoring_ZeroSamplesShowDashes_AndButtonsFollowState()
    {
        // v2.9.2 (Bug 5): a fresh page (zero samples) showed
        // "Availability 100.0%" and "Stability 0/100", and every
        // command button looked enabled regardless of state. The
        // display texts must be "—" until the first sample, and the
        // enabled flags must match the Stopped state exactly.
        Host(() => new MonitoringPage(), 1920, 1080, page =>
        {
            var vm = Assert.IsType<MonitoringViewModel>(page.DataContext);
            Assert.Equal(0, vm.SampleCount);
            Assert.Equal("—", vm.AvailabilityText);
            Assert.Equal("—", vm.AvgLatencyText);
            Assert.Equal("—", vm.StabilityText);
            Assert.True(vm.StartEnabled);
            Assert.False(vm.PauseEnabled);
            Assert.False(vm.ResumeEnabled);
            Assert.False(vm.StopEnabled);
            Assert.True(vm.MultiTargetStartEnabled);
            Assert.False(vm.MultiTargetStopEnabled);
            vm.MultiTargetState = "Running";
            Assert.False(vm.MultiTargetStartEnabled);
            Assert.True(vm.MultiTargetStopEnabled);
            vm.MultiTargetState = "Stopped";
            Assert.True(vm.MultiTargetStartEnabled);
            Assert.False(vm.MultiTargetStopEnabled);
        });
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    public void SystemStatus_CaptureConstructionLabelDoesNotCollideWithItsValue(double width, double height)
    {
        Host(() => new SystemStatusPage(), width, height, page =>
        {
            var label = Named<TextBlock>(page, "CaptureConstructionLabel");
            var value = Named<TextBlock>(page, "CaptureConstructionValue");
            var labelBounds = BoundsOf(label, page);
            var valueBounds = BoundsOf(value, page);
            Assert.True(labelBounds.Right <= valueBounds.Left + 0.5,
                $"label [{labelBounds.Left:0.0}..{labelBounds.Right:0.0}] collides with value [{valueBounds.Left:0.0}..{valueBounds.Right:0.0}]");
            AssertWithinPage(labelBounds, width, height, "capture-construction label");
            AssertWithinPage(valueBounds, width, height, "capture-construction value");
            // The label wraps (2.9.1 fix): its text is laid out inside
            // its own column rather than running under the value.
            Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
        });
    }
}
