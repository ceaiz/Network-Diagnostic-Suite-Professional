using System.Windows;
using NetworkDiagnostic.Core.Statistics;

namespace NetworkDiagnostic.Visualization;

/// <summary>
/// Keeps code-rendered plots aligned with the WPF theme palette. The GUI ThemeService calls
/// <see cref="Apply"/> whenever the user toggles dark/light, and every chart host subscribes
/// to <see cref="ThemeChanged"/> to repaint immediately (no click/hover needed).
///
/// v2.8.0 (Part D): every colour now comes from
/// <see cref="ChartPalette"/> in Core — the single design-language source
/// the web dashboard consumes too — instead of literals local to this file.
/// </summary>
public static class PlotTheme
{
    public static bool IsDark { get; private set; } = true;

    public static event EventHandler<string>? ThemeChanged;

    private static readonly ScottPlot.Color Transparent = new(0, 0, 0, 0);
    private static ScottPlot.Color TextColor => ScottPlot.Color.FromHex(
        IsDark ? ChartPalette.TextDarkHex : ChartPalette.TextLightHex);
    private static ScottPlot.Color GridColor => ScottPlot.Color.FromHex(
        IsDark ? ChartPalette.GridDarkHex : ChartPalette.GridLightHex);
    private static ScottPlot.Color GridMinorColor => GridColor.WithAlpha(0.45);

    /// <summary>Pushes the current theme onto every subscribed chart host.</summary>
    public static void Apply(string themeName)
    {
        IsDark = !string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase);
        ThemeChanged?.Invoke(null, themeName);
    }

    /// <summary>Styles a plot so text, grid and legend follow the active theme. The plot
    /// background stays transparent so the WPF card behind it supplies the surface color.</summary>
    public static void Style(ScottPlot.Plot plot)
    {
        plot.FigureBackground.Color = Transparent;
        plot.DataBackground.Color = Transparent;
        plot.Axes.Color(TextColor);
        plot.Grid.MajorLineColor = GridColor;
        plot.Grid.MinorLineColor = GridMinorColor;
        // v2.9.2 (Bug 2): the legend gets an OPAQUE card surface with a
        // border — the old transparent background let plot data show
        // through the legend text and made it unreadable over lines.
        plot.Legend.BackgroundColor = ScottPlot.Color.FromHex(
            IsDark ? ChartPalette.CardDarkHex : ChartPalette.CardLightHex);
        plot.Legend.FontColor = TextColor;
        plot.Legend.OutlineColor = GridColor;
        plot.Legend.OutlineWidth = 1;
        plot.Font.Set(ChartPalette.FontFamily);
    }

    /// <summary>Tick/text color matching the active theme, for plot elements drawn manually.</summary>
    public static ScottPlot.Color CurrentTextColor => TextColor;
    public static ScottPlot.Color CurrentGridColor => GridColor;

    /// <summary>Series colour by index, from the shared palette.</summary>
    public static ScottPlot.Color SeriesColor(int index) =>
        ScottPlot.Color.FromHex(ChartPalette.SeriesHexAt(index));

    public static ScottPlot.Color GoodColor => ScottPlot.Color.FromHex(ChartPalette.GoodHex);
    public static ScottPlot.Color WarnColor => ScottPlot.Color.FromHex(ChartPalette.WarnHex);
    public static ScottPlot.Color BadColor => ScottPlot.Color.FromHex(ChartPalette.BadHex);

    /// <summary>Gauge zone colour for a scale fraction (shared zone boundaries).</summary>
    public static ScottPlot.Color ZoneColor(double fraction) =>
        ScottPlot.Color.FromHex(ChartPalette.ZoneHex(fraction));
}

/// <summary>
/// Heatmap colormap (v2.8.0 item 16): interpolates the shared
/// <see cref="ChartPalette.HeatRampHex"/> ramp, so the desktop heatmap and
/// the web canvas heatmap shade intensities identically.
/// </summary>
public sealed class ChartColormap : ScottPlot.IColormap
{
    private static readonly ScottPlot.Color[] Stops =
        [.. ChartPalette.HeatRampHex.Select(ScottPlot.Color.FromHex)];

    public string Name => "ChartPaletteHeat";

    public ScottPlot.Color GetColor(double position)
    {
        var scaled = Math.Clamp(position, 0, 1) * (Stops.Length - 1);
        var index = (int)Math.Floor(scaled);
        if (index >= Stops.Length - 1) return Stops[^1];
        var fraction = (float)(scaled - index);
        var a = Stops[index];
        var b = Stops[index + 1];
        return new ScottPlot.Color(
            (byte)(a.Red + (b.Red - a.Red) * fraction),
            (byte)(a.Green + (b.Green - a.Green) * fraction),
            (byte)(a.Blue + (b.Blue - a.Blue) * fraction));
    }
}
