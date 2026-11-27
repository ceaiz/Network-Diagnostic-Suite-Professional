using System.Collections.Concurrent;
using NetworkDiagnostic.Core.Statistics;

namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>The per-chart view state that must survive navigation
/// (v2.9.0, Part 0 item 3): the user-selected chart kind and time range.</summary>
/// <param name="Kind">The chart kind the user selected for the chart.</param>
/// <param name="Range">The time-range window the user selected.</param>
public sealed record ChartViewState(ChartKind Kind, ChartRange Range);

/// <summary>
/// v2.9.0 (Part 0, item 3): process-wide store of <see cref="ChartViewState"/>
/// keyed by a stable chart identity. The root cause this fixes: pages are
/// hosted through DataTemplates, so EVERY navigation destroys the page's
/// controls and constructs fresh ones — a returning user got brand-new
/// ChartViews with the default kind, the default "All" range and no
/// displayed series, and watched the charts visibly reset and jump before
/// settling. ChartView now saves its kind + range here on change and on
/// unload, and restores them when a new instance with the same
/// <see cref="ChartView.StateKey"/> is created, so a navigation round-trip
/// is invisible: same kind, same range, current data drawn once.
/// </summary>
public static class ChartViewStateStore
{
    private static readonly ConcurrentDictionary<string, ChartViewState> States = new(StringComparer.Ordinal);

    /// <summary>Saves (or replaces) the state for a chart key.</summary>
    public static void Save(string key, ChartViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(key)) return;
        States[key] = state;
    }

    /// <summary>Reads the state saved for a chart key, if any.</summary>
    public static bool TryGet(string key, out ChartViewState? state)
    {
        state = null;
        if (string.IsNullOrWhiteSpace(key)) return false;
        return States.TryGetValue(key, out state);
    }

    /// <summary>Drops every saved state (app shutdown / tests).</summary>
    public static void Clear() => States.Clear();
}
