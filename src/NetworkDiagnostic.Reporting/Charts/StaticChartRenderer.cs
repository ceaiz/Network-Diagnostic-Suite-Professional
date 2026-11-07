using ScottPlot;

namespace NetworkDiagnostic.Reporting.Charts;

/// <summary>Headless chart renderer for report embedding. UI-independent (plain ScottPlot core).</summary>
public static class StaticChartRenderer
{
    private static readonly ScottPlot.Color[] Palette =
        [Colors.SteelBlue, Colors.OrangeRed, Colors.SeaGreen, Colors.Purple, Colors.Gray];

    public static byte[] RenderSeriesPng(string title, string yLabel,
        IReadOnlyList<(string Label, IReadOnlyList<double> Values)> series, int width = 1000, int height = 500)
    {
        var plot = new Plot();
        var maxLength = series.Count == 0 ? 0 : series.Max(s => s.Values.Count);
        for (var s = 0; s < series.Count; s++)
        {
            var values = series[s].Values;
            if (values.Count == 0) continue;
            var coordinates = values.Select((v, i) => new Coordinates((double)i, v)).ToArray();
            var scatter = plot.Add.Scatter(coordinates);
            scatter.LegendText = series[s].Label;
            scatter.Color = Palette[s % Palette.Length];
            scatter.LineWidth = 2;
        }
        if (maxLength > 0)
        {
            plot.Title(title);
            plot.Axes.Bottom.Label.Text = "Measurement sequence";
            plot.Axes.Left.Label.Text = yLabel;
            plot.ShowLegend();
        }
        return plot.GetImageBytes(width, height);
    }

    public static byte[] RenderBarsPng(string title, string yLabel,
        IReadOnlyList<(string Label, double Value)> bars, int width = 1000, int height = 500)
    {
        var plot = new Plot();
        if (bars.Count > 0)
        {
            var positions = Enumerable.Range(0, bars.Count).Select(i => (double)i).ToArray();
            var barPlot = plot.Add.Bars(positions, bars.Select(b => b.Value).ToArray());
            for (var i = 0; i < barPlot.Bars.Count; i++)
            {
                barPlot.Bars[i].Label = bars[i].Value.ToString("0.##");
                barPlot.Bars[i].Size = 0.6;
            }
            plot.Title(title);
            plot.Axes.Left.Label.Text = yLabel;
            plot.Axes.SetLimitsX(-0.7, bars.Count - 0.3);
        }
        return plot.GetImageBytes(width, height);
    }
}
