namespace NetworkDiagnostic.Core.Options;

/// <summary>
/// The single definition of what <see cref="AppSettings.LowResourceMode"/>
/// does to UI refresh cadence (v2.7.0, Phase 2). Consumers (Live Monitoring
/// page chart timer, Traffic Inspector packet/chart timers) scale their
/// NORMAL interval through <see cref="ScaleRefreshInterval"/> so the factor
/// can never drift between pages. Capture, monitoring probes, buffers and
/// drop policies are never scaled — see the setting's own documentation.
/// </summary>
public static class LowResourcePolicy
{
    /// <summary>Refresh intervals are multiplied by this factor while
    /// low-resource mode is on (500 ms → 1500 ms, 1 s → 3 s).</summary>
    public const int RefreshIntervalMultiplier = 3;

    /// <summary>Returns <paramref name="normalInterval"/> scaled for the
    /// mode: unchanged when off, ×<see cref="RefreshIntervalMultiplier"/>
    /// when on.</summary>
    public static TimeSpan ScaleRefreshInterval(TimeSpan normalInterval, bool lowResourceMode) =>
        lowResourceMode ? normalInterval * RefreshIntervalMultiplier : normalInterval;
}
