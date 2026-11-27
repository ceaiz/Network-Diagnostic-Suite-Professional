using NetworkDiagnostic.Core.Time;

namespace NetworkDiagnostic.Core.Services;

/// <summary>
/// The dashboard chart-series wire shape: a <see cref="TimeSeriesBuffer"/>
/// as <c>[unixSeconds, value]</c> pairs, exactly as the snapshot's
/// <c>series</c> object carries them to the SPA. Extracted from
/// WebDashboardService in v2.9.1 (Item 2) so the chart-series
/// end-to-end test exercises the EXACT production mapping — before,
/// the only dashboard E2E covered the traffic feed and the chart
/// series were asserted nowhere; the GUI-side service cannot be
/// constructed from the integration tests (it needs the WPF shell).
/// The server serves the points verbatim, whatever their age: which
/// of them fall inside the selected window is the client's decision
/// (and since 2.9.1 the client anchors that window to the data — see
/// DashboardAssets.windowAnchor).
/// </summary>
public static class DashboardSeries
{
    /// <summary>Maps a series buffer to ordered [unixSeconds, value]
    /// pairs (values rounded to 2 decimals, as the dashboard has
    /// always served them).</summary>
    public static double[][] FromBuffer(TimeSeriesBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var snap = buffer.SnapshotArray();
        var result = new double[snap.Length][];
        for (var i = 0; i < snap.Length; i++)
            result[i] = [snap[i].Time.ToUnixTimeSeconds(), Math.Round(snap[i].Value, 2)];
        return result;
    }
}
