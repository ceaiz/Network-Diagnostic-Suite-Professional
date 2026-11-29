using System.Reflection;
using System.Windows;
using NetworkDiagnostic.Visualization;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.0 (§3.1 integration audit): the theme-subscription lifecycle
/// regression. The new chart views subscribed to PlotTheme.ThemeChanged
/// in their constructors but unsubscribed on Unloaded without ever
/// re-subscribing — a view on a cached page that was navigated away
/// and back would silently stop following theme changes. The
/// Loaded/Unloaded handlers now call the guarded Subscribe/Unsubscribe
/// pair; this test drives that pair directly (a detached layout pass
/// cannot raise real Loaded/Unloaded without a presentation source)
/// and asserts the observable contract through PlotTheme.Apply:
/// unsubscribed ⇒ no render, re-subscribed ⇒ render, double
/// subscribe ⇒ still exactly one render per theme change.
/// Windows-CI only, like the rest of this project.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class ThemeLifecycleTests
{
    private static void Call(object view, string method) =>
        view.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            ?.Invoke(view, null);

    private static int Count(object view) =>
        (int)(view.GetType().GetProperty("RenderCount")?.GetValue(view) ?? -1);

    private static void AssertLifecycle(Func<FrameworkElement> factory, Action<FrameworkElement> prime)
    {
        StaAppHost.Run(() =>
        {
            var view = factory();
            prime(view);
            view.Measure(new Size(400, 220));
            view.Arrange(new Rect(0, 0, 400, 220));
            view.UpdateLayout();

            // Unloaded: a theme change must NOT reach the view.
            Call(view, "UnsubscribeTheme");
            var before = Count(view);
            PlotTheme.Apply("Light");
            Assert.Equal(before, Count(view));

            // Re-loaded (twice — the guard must hold): exactly one render.
            Call(view, "SubscribeTheme");
            Call(view, "SubscribeTheme");
            PlotTheme.Apply("Dark");
            Assert.Equal(before + 1, Count(view));
            return true;
        });
    }

    [Fact]
    public void ChartPanelView_theme_subscription_survives_unload_reload() =>
        AssertLifecycle(() => new ChartPanelView(), view =>
        {
            var chart = (ChartPanelView)view;
            chart.StateKey = "Lifecycle.Test";
            chart.Specs =
            [
                new NetworkDiagnostic.Core.Presentation.ChartSeriesSpec(
                    "s", "S", "#5B9BD5", NetworkDiagnostic.Core.Presentation.ChartSeriesKind.Line,
                    [new NetworkDiagnostic.Core.Presentation.ChartPoint(0, 1),
                     new NetworkDiagnostic.Core.Presentation.ChartPoint(1, 2)]),
            ];
        });

    [Fact]
    public void GaugePanelView_theme_subscription_survives_unload_reload() =>
        AssertLifecycle(() => new GaugePanelView(), view =>
        {
            var gauge = (GaugePanelView)view;
            gauge.Min = 0; gauge.Max = 100; gauge.Value = 42;
        });

    [Fact]
    public void HeatmapPanelView_theme_subscription_survives_unload_reload() =>
        AssertLifecycle(() => new HeatmapPanelView(), view =>
        {
            var heat = (HeatmapPanelView)view;
            heat.Values = new double[,] { { 1, 2 }, { 3, 4 } };
        });
}
