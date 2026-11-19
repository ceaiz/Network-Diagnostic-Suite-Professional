using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

/// <summary>
/// Smart outage correlation (v2.1.0). Pure, thread-safe evaluator fed with the
/// multi-target tracker's snapshots after each probe round: when a large share
/// of targets is Down at the same time, the likely cause is the shared path —
/// the local uplink / ISP — not every destination failing independently, so a
/// single correlated alert is raised instead of treating each target as an
/// unrelated outage.
///
/// Rules (all must hold to enter the outage state):
///  - at least <see cref="MinTargets"/> targets are being watched;
///  - at least <see cref="MinDown"/> of them are Down;
///  - the Down share is at least <see cref="DownShareThreshold"/> (60%).
/// The alert fires once on entering the state and once on leaving it
/// (recovery), never repeatedly while the state persists — the same
/// transition-only discipline as the per-target alerts. Per-target alerts are
/// NOT suppressed; this is an additional, explanatory event.
/// </summary>
public sealed class OutageCorrelator
{
    /// <summary>Minimum watched targets before correlation applies.</summary>
    public const int MinTargets = 3;
    /// <summary>Minimum simultaneously-down targets.</summary>
    public const int MinDown = 3;
    /// <summary>Minimum down share (0–1) of all watched targets.</summary>
    public const double DownShareThreshold = 0.6;

    private readonly object _sync = new();
    private bool _inOutage;

    /// <summary>True while the correlated outage state is active.</summary>
    public bool InOutage { get { lock (_sync) { return _inOutage; } } }

    /// <summary>The pure outage predicate over a snapshot set.</summary>
    public static bool IsMassOutage(IReadOnlyList<TargetStatusSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (snapshots.Count < MinTargets) return false;
        var down = snapshots.Count(s => s.Status == TargetStatus.Down);
        return down >= MinDown && (double)down / snapshots.Count >= DownShareThreshold;
    }

    /// <summary>
    /// Feeds one round of snapshots. Returns a <see cref="NetworkEvent"/> when
    /// the state transitions (into outage: Warning severity; out of outage:
    /// recovery/Information), otherwise null. The event is shaped like the
    /// tracker's alert events so it can flow through the same raise/record path.
    /// </summary>
    public NetworkEvent? Evaluate(IReadOnlyList<TargetStatusSnapshot> snapshots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var outage = IsMassOutage(snapshots);
        lock (_sync)
        {
            if (outage == _inOutage) return null;
            _inOutage = outage;
            var down = snapshots.Count(s => s.Status == TargetStatus.Down);
            if (outage)
            {
                var names = string.Join(", ",
                    snapshots.Where(s => s.Status == TargetStatus.Down)
                             .Take(5).Select(s => string.IsNullOrWhiteSpace(s.Name) ? s.Host : s.Name));
                var message =
                    $"Likely ISP/uplink outage: {down} of {snapshots.Count} monitored targets are down at the same time ({names}). " +
                    "The shared path (router, modem or ISP) is the probable cause, not the individual destinations.";
                return new NetworkEvent(now, EventCategory.Connectivity, EventSeverity.Warning,
                    "MultiTarget", message, message);
            }
            var restored =
                $"Uplink appears restored: {down} of {snapshots.Count} monitored targets remain down.";
            return new NetworkEvent(now, EventCategory.Connectivity, EventSeverity.Informational,
                "MultiTarget", restored, restored);
        }
    }

    /// <summary>Resets the state machine (used when the monitor restarts).</summary>
    public void Reset()
    {
        lock (_sync) { _inOutage = false; }
    }
}
