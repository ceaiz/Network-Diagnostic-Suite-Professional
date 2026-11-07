using System.Windows;

namespace NetworkDiagnostic.Visualization;

/// <summary>
/// Keeps code-rendered plots aligned with the WPF theme palette. The GUI ThemeService calls
/// <see cref="Apply"/> whenever the user toggles dark/light, and every chart host subscribes
/// to <see cref="ThemeChanged"/> to repaint immediately (no click/hover needed).
/// </summary>
public static class PlotTheme
{
    public static bool IsDark { get; private set; } = true;

    public static event EventHandler<string>? ThemeChanged;

    private static readonly ScottPlot.Color Transparent = new(0, 0, 0, 0);
    private static ScottPlot.Color TextColor =>
        IsDark ? new ScottPlot.Color(0xE7, 0xEE, 0xF7) : new ScottPlot.Color(0x17, 0x29, 0x3C);
    private static ScottPlot.Color GridColor =>
        IsDark ? new ScottPlot.Color(0x22, 0x30, 0x46) : new ScottPlot.Color(0xE0, 0xE7, 0xEF);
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
        plot.Legend.BackgroundColor = Transparent;
    }

    /// <summary>Tick/text color matching the active theme, for plot elements drawn manually.</summary>
    public static ScottPlot.Color CurrentTextColor => TextColor;
    public static ScottPlot.Color CurrentGridColor => GridColor;
}
