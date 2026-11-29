using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetworkDiagnostic.GUI;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.GUI.Services;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.0 (§2.6): the six-configuration layout matrix — three sizes
/// (the documented minimum client area 1024×640, 1366×768, 1920×1080)
/// × two DPI scales (100%, 150%). DPI is simulated the standard way:
/// the page is laid out at size/scale with a matching LayoutTransform,
/// which produces exactly the layout pressure a scaled display does.
/// Per configuration, on the four chart-bearing pages:
///  • no text-bearing button is clipped (ActualWidth ≥ DesiredSize);
///  • no element escapes the page horizontally (elements inside a
///    DataGrid or a scrollable ScrollViewer are governed by their
///    own viewport and excluded — reachability there is scrolling,
///    not loss);
///  • the Monitoring target grid keeps Name/Host at their minimums.
/// Detached layout pass (the LayoutVerification pattern — no window).
/// Windows-CI only, like the rest of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class LayoutMatrixTests
{
    public static IEnumerable<object[]> Configs()
    {
        foreach (var (w, h) in new[] { (1024.0, 640.0), (1366.0, 768.0), (1920.0, 1080.0) })
            foreach (var scale in new[] { 1.0, 1.5 })
                yield return new object[] { w, h, scale };
    }

    private static void Host(Func<FrameworkElement> pageFactory, double width, double height, double scale, Action<FrameworkElement, double> assert)
    {
        StaAppHost.Run(() =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-matrix-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            var provider = AppServices.BuildServiceProvider(appData);
            var servicesField = typeof(App).GetField("_services", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("App._services field not found.");
            servicesField.SetValue(Application.Current, provider);
            try
            {
                var page = pageFactory();
                page.LayoutTransform = new ScaleTransform(scale, scale);
                var logical = new Size(width / scale, height / scale);
                page.Measure(logical);
                page.Arrange(new Rect(0, 0, logical.Width, logical.Height));
                page.UpdateLayout();
                assert(page, logical.Width);
            }
            finally
            {
                servicesField.SetValue(Application.Current, null);
                provider.Dispose();
            }
            return true;
        });
    }

    private static IEnumerable<FrameworkElement> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe) yield return fe;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static bool HasGoverningViewport(FrameworkElement element, FrameworkElement page)
    {
        DependencyObject? current = VisualTreeHelper.GetParent(element);
        while (current is not null && !ReferenceEquals(current, page))
        {
            if (current is DataGrid) return true;
            if (current is ScrollViewer sv
                && (sv.HorizontalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible
                    || sv.VerticalScrollBarVisibility is ScrollBarVisibility.Auto or ScrollBarVisibility.Visible))
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static void AssertPage(FrameworkElement page, double logicalWidth, string pageName, string config)
    {
        foreach (var element in Descendants(page))
        {
            if (element is Button button && button.Content is string text && text.Length > 0)
            {
                // DesiredSize INCLUDES the element's margins; ActualWidth
                // does not. Comparing them raw flags every margined button
                // by exactly its margin sum (CI #157: 'Start' short by
                // exactly its 14 px of margin at all six configs, '1m' by
                // its 2 px, 'Weekly summary' by its 8 px — the constancy
                // across sizes is the tell). The clip check proper is:
                // actual content width must cover the desired CONTENT
                // width (desired minus margins).
                var contentDesired = button.DesiredSize.Width - button.Margin.Left - button.Margin.Right;
                Assert.True(button.ActualWidth >= contentDesired - 1.0,
                    $"{pageName} [{config}]: button '{text}' clipped — actual {button.ActualWidth:0.0} < desired content {contentDesired:0.0}");
            }
            if (element.ActualWidth == 0 || HasGoverningViewport(element, page)) continue;
            var bounds = element.TransformToAncestor(page)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            Assert.True(bounds.Right <= logicalWidth + 0.6,
                $"{pageName} [{config}]: {element.GetType().Name} escapes horizontally — right edge {bounds.Right:0.0} > {logicalWidth:0.0}");
        }
    }

    [Theory]
    [MemberData(nameof(Configs))]
    public void Dashboard_layout_holds(double w, double h, double scale)
        => Host(() => new DashboardPage(), w, h, scale,
            (page, lw) => AssertPage(page, lw, "Dashboard", $"{w}x{h}@{scale}x"));

    [Theory]
    [MemberData(nameof(Configs))]
    public void Monitoring_layout_holds_and_target_columns_survive(double w, double h, double scale)
        => Host(() => new MonitoringPage(), w, h, scale, (page, lw) =>
        {
            AssertPage(page, lw, "Monitoring", $"{w}x{h}@{scale}x");
            var grid = (DataGrid)(page.FindName("TargetsGrid")
                ?? throw new InvalidOperationException("TargetsGrid not found"));
            // Name (index 0) and Host (index 1) keep their minimums:
            var name = grid.Columns[0];
            var host = grid.Columns[1];
            Assert.True(name.ActualWidth >= name.MinWidth - 0.6,
                $"Monitoring [{w}x{h}@{scale}x]: Name column collapsed to {name.ActualWidth:0.0} (min {name.MinWidth})");
            Assert.True(host.ActualWidth >= host.MinWidth - 0.6,
                $"Monitoring [{w}x{h}@{scale}x]: Host column collapsed to {host.ActualWidth:0.0} (min {host.MinWidth})");
        });

    [Theory]
    [MemberData(nameof(Configs))]
    public void TrafficInspector_layout_holds(double w, double h, double scale)
        => Host(() => new TrafficInspectorPage(), w, h, scale,
            (page, lw) => AssertPage(page, lw, "TrafficInspector", $"{w}x{h}@{scale}x"));

    [Theory]
    [MemberData(nameof(Configs))]
    public void Reports_layout_holds(double w, double h, double scale)
        => Host(() => new ReportsPage(), w, h, scale,
            (page, lw) => AssertPage(page, lw, "Reports", $"{w}x{h}@{scale}x"));
}
