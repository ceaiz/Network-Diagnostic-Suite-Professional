using System.Globalization;
using System.Windows.Data;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>Converts a live-monitoring bool to the toggle button text ("Live node status"/"Stop live status").</summary>
public sealed class BoolToLiveTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? "Stop live status" : "Live node status";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Maps a sidebar group key ("Monitoring"/"Analysis"/"System") to its localized header (v2.0.0).</summary>
public sealed class GroupHeaderConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is string group ? LocalizationService.Get("Str.Group." + group, group.ToUpperInvariant()) : value ?? "";

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
