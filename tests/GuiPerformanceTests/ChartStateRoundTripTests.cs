using System.Windows;
using System.Windows.Threading;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.9.0 (Part 0, item 3): navigation must not reset charts. Pages are
/// hosted through DataTemplates, so leaving a section DESTROYS its
/// ChartPanels and returning constructs fresh ones — in v2.8.0 the fresh
/// charts came up with the default kind, the default "All" range and no
/// displayed series, and visibly jumped before settling. ChartPanelView now
/// persists kind + range in <see cref="ChartViewStateStore"/> under a
/// stable <see cref="ChartPanelView.StateKey"/>; this test proves a destroyed
/// and recreated chart comes back with exactly the state the user left.
/// Runs on Windows CI (WPF); it cannot run in the Linux sandbox.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class ChartStateRoundTripTests
{
    [Fact]
    public void Chart_kind_and_range_survive_view_recreation()
    {
        StaAppHost.Run(() =>
        {
            ChartViewStateStore.Clear();
            var first = new ChartPanelView { StateKey = "Test.RoundTrip" };
            var window = new Window
            {
                Content = first,
                Width = 800,
                Height = 500,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false
            };
            window.Show();
            Pump();

            first.SetKind(ChartKind.Bar);
            first.SetRange(ChartRange.FiveMinutes);
            Assert.Equal(new ChartViewState(ChartKind.Bar, ChartRange.FiveMinutes), first.CurrentState);

            // Navigation away: the window (and with it the chart) is
            // destroyed, exactly like a DataTemplate host swap.
            window.Close();
            Pump();

            // Navigation back: a brand-new ChartPanelView with the same key
            // restores the user's kind + range instead of the defaults.
            var second = new ChartPanelView { StateKey = "Test.RoundTrip" };
            Assert.Equal(ChartKind.Bar, second.CurrentState.Kind);
            Assert.Equal(ChartRange.FiveMinutes, second.CurrentState.Range);
            ChartViewStateStore.Clear();
            return true;
        });
    }

    [Fact]
    public void Chart_without_a_state_key_keeps_the_defaults()
    {
        StaAppHost.Run(() =>
        {
            var chart = new ChartPanelView();
            Assert.Equal(ChartKind.Line, chart.CurrentState.Kind);
            // v3.0.0 fix round (#2): the default window is OneHour, not All —
            // opening on All compressed the live session (seeded with 24 h of
            // persisted samples) into two point clusters. "All" remains one click away.
            Assert.Equal(ChartRange.OneHour, chart.CurrentState.Range);
            return true;
        });
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
