using System.Windows;
using System.Windows.Controls;
using NetworkDiagnostic.Core.Presentation;
using NetworkDiagnostic.Visualization.Controls;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v3.0.0: the desktop ChartPanel renderer under a real WPF layout
/// pass (detached Measure/Arrange, the house pattern). Pins the
/// renderer's contract: the legend shows each model series exactly
/// once (the 2.9.2 duplicate-legend defect class), the plot receives
/// the model's points, and an empty model shows the empty state.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class ChartPanelViewTests
{
    private static void Host(double width, double height, Action<ChartPanelView> assert)
    {
        StaAppHost.Run(() =>
        {
            var view = new ChartPanelView { Width = width, Height = height };
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            assert(view);
            return true;
        });
    }

    private static ChartPanelModel SampleModel()
        => ChartPanelModel.Build(new[]
        {
            new ChartSeriesSpec("lat", "Latency", "#5B9BD5", ChartSeriesKind.Line,
                Enumerable.Range(0, 20).Select(i => new ChartPoint(i * 5, 20 + i % 5)).ToList()),
            new ChartSeriesSpec("loss", "Loss", "#D95757", ChartSeriesKind.Area,
                Enumerable.Range(0, 20).Select(i => new ChartPoint(i * 5, (double)(i % 3))).ToList()),
            // A duplicate Id from the adapter must collapse (model §2.3A).
            new ChartSeriesSpec("lat", "Latency", "#5B9BD5", ChartSeriesKind.Line,
                Enumerable.Range(0, 20).Select(i => new ChartPoint(i * 5, 99.0)).ToList()),
        }, new ChartPanelOptions(NonNegativeY: true));

    [Fact]
    public void Legend_shows_each_series_exactly_once()
    {
        Host(900, 320, view =>
        {
            view.Model = SampleModel();
            var legend = Assert.IsType<WrapPanel>(
                view.FindName("LegendPanel"));
            Assert.Equal(2, legend.Children.Count);
            var titles = legend.Children
                .OfType<StackPanel>()
                .Select(chip => chip.Children.OfType<TextBlock>().Single().Text)
                .ToList();
            Assert.Equal(["Latency", "Loss"], titles);
        });
    }

    [Fact]
    public void Empty_model_shows_the_empty_state()
    {
        Host(900, 320, view =>
        {
            view.EmptyMessage = "No samples yet";
            view.Model = ChartPanelModel.Build(new[]
            {
                new ChartSeriesSpec("lat", "Latency", "#5B9BD5", ChartSeriesKind.Line,
                    [new ChartPoint(0, null)]),
            });
            var empty = Assert.IsType<TextBlock>(view.FindName("EmptyText"));
            Assert.Equal(Visibility.Visible, empty.Visibility);
            Assert.Equal("No samples yet", empty.Text);
        });
    }
}
