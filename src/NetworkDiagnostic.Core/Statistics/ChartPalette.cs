namespace NetworkDiagnostic.Core.Statistics;

/// <summary>
/// THE single source of the v2.8.0 chart design language (Part D): one
/// theme-aware palette + typography consumed by BOTH chart surfaces —
/// the desktop ScottPlot charts (via PlotTheme in the Visualization
/// project, which reads these hex values) and the web dashboard (whose
/// CSS custom properties and canvas colours are these same values;
/// DashboardAssets' literals are pinned to them by GuiAssetTests).
/// Change a colour here and both surfaces follow.
///
/// Series colours keep the pre-2.8 identity (the palette the app has
/// always used) so the overhaul restyles without rebranding.
/// </summary>
public static class ChartPalette
{
    /// <summary>Series colours, in assignment order (series 0, 1, 2, …).</summary>
    public static IReadOnlyList<string> SeriesHex { get; } =
        ["#5B9BD5", "#D95757", "#37B26C", "#D9A13B", "#9B6FD0", "#4EC9D4"];

    public static string SeriesHexAt(int index) =>
        SeriesHex[((index % SeriesHex.Count) + SeriesHex.Count) % SeriesHex.Count];

    // Semantic zone colours (gauge zones, status, thresholds).
    public const string GoodHex = "#37B26C";
    public const string WarnHex = "#D9A13B";
    public const string BadHex = "#D95757";
    public const string InfoHex = "#5B9BD5";

    // Chart chrome per theme.
    public const string TextDarkHex = "#E7EEF7";
    public const string TextLightHex = "#17293C";
    public const string GridDarkHex = "#223046";
    public const string GridLightHex = "#E0E7EF";
    public const string MutedDarkHex = "#93A5BC";
    public const string MutedLightHex = "#5C6C82";

    // Web dashboard surfaces per theme (the SPA's --window/--card/… tokens).
    public const string WindowDarkHex = "#10161F";
    public const string CardDarkHex = "#172130";
    public const string CardBorderDarkHex = "#263449";
    public const string WindowLightHex = "#F4F7FB";
    public const string CardLightHex = "#FFFFFF";
    public const string CardBorderLightHex = "#D5DEE9";

    /// <summary>Heatmap intensity ramp (low → high), shared by the desktop
    /// ScottPlot colormap and the web canvas heatmap.</summary>
    public static IReadOnlyList<string> HeatRampHex { get; } =
        ["#172130", "#1D4E6B", "#2E7D9E", "#37B26C", "#D9A13B", "#D95757"];

    /// <summary>Chart typography: one family + the title/body sizes both
    /// surfaces use (WPF FontSize / CSS px are the same unit here).</summary>
    public const string FontFamily = "Segoe UI";
    public const double TitleFontSize = 14;
    public const double BodyFontSize = 12.5;
    public const double TickFontSize = 11;

    /// <summary>Gauge zone boundaries as fractions of the scale: below
    /// <see cref="GaugeWarnFraction"/> is the good zone, below
    /// <see cref="GaugeBadFraction"/> the warning zone, above it the bad
    /// zone. For lower-is-better gauges (latency) the zones read in the
    /// same direction; for higher-is-better gauges (quality score) the
    /// caller inverts the fraction before applying the zones.</summary>
    public const double GaugeWarnFraction = 0.60;
    public const double GaugeBadFraction = 0.85;

    /// <summary>The zone colour for a scale fraction in [0, 1].</summary>
    public static string ZoneHex(double fraction) =>
        fraction < GaugeWarnFraction ? GoodHex :
        fraction < GaugeBadFraction ? WarnHex : BadHex;
}
