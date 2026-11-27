using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

/// <summary>Health of one multi-target monitoring entry (v2.0.0). Declared in
/// ascending severity order so the worst-of rollup is a simple maximum:
/// a group is only as healthy as its unhealthiest member.</summary>
public enum TargetStatus
{
    /// <summary>Never probed yet (or no probe outcome recorded).</summary>
    Unknown = 0,
    /// <summary>Reachable within the latency warning threshold.</summary>
    Ok = 1,
    /// <summary>Reachable, but slower than the latency warning threshold.</summary>
    Warning = 2,
    /// <summary>Unreachable.</summary>
    Down = 3
}

/// <summary>One probe outcome for one target, reduced to the facts the tracker
/// needs. Produced by <see cref="MultiTargetMonitor"/> from a ping/HTTP result,
/// or fabricated directly in tests — the tracker itself never touches the network.</summary>
public sealed record TargetProbeOutcome(
    bool Reachable, double? LatencyMs, DateTimeOffset Timestamp, string? Error = null);

/// <summary>Immutable point-in-time view of one target, shaped for the grid UI:
/// one row per target. <see cref="LastCheckedUtc"/> is null until the first probe.</summary>
public sealed record TargetStatusSnapshot(
    string Name, string Host, string Group, TargetStatus Status,
    double? LastLatencyMs, DateTimeOffset? LastCheckedUtc, int ConsecutiveFailures);

/// <summary>The result of applying one probe outcome: the snapshots before and
/// after, whether the status changed, and the alert decision. <see cref="Alert"/>
/// is non-null exactly when <see cref="ShouldAlert"/> is true, so callers can
/// raise/record it without re-deriving any of the suppression rules.</summary>
public sealed record TargetTransition(
    TargetStatusSnapshot Previous, TargetStatusSnapshot Current,
    bool Changed, bool ShouldAlert, NetworkEvent? Alert);

/// <summary>
/// Pure, thread-safe state tracker for multi-target monitoring (v2.0.0). Given
/// probe outcomes it maintains the current status per target, detects
/// transitions, rolls statuses up per group (worst-of) and decides whether a
/// transition should raise an alert. Alert decisions honour the same three
/// suppression rules as the single-target engine: the target's own
/// <see cref="MonitorTarget.AlertsEnabled"/> switch, per-group muting
/// (<see cref="AppSettings.MutedTargetGroups"/>) and maintenance windows
/// (injected as a predicate, exactly like <see cref="MonitoringEngine"/>
/// receives one; see <see cref="IsMaintenanceSuppressed"/> for the standard
/// wiring). State always advances even when an alert is suppressed — a target
/// that goes down inside a maintenance window does not re-alert when the
/// window ends while it is still down. Only transitions into
/// <see cref="TargetStatus.Down"/> and the recovery from Down back to
/// <see cref="TargetStatus.Ok"/> alert; Warning transitions never do.
/// All state sits behind one lock and snapshots are immutable records, so
/// readers (the grid UI) can enumerate them safely at any time.
/// </summary>
public sealed class TargetStatusTracker
{
    private readonly object _sync = new();
    // v2.9.0 (Part C, finding 13): keyed by the name+host COMPOSITE, not
    // the display name alone — two targets sharing a display name (legal:
    // settings de-duplication is by host+kind+port) used to overwrite
    // each other's snapshot, alert identity and outage correlation every
    // round. The snapshot's Name stays the display name.
    private readonly Dictionary<string, TargetStatusSnapshot> _byName = new(StringComparer.OrdinalIgnoreCase);

    private static string KeyFor(string name, string? host) =>
        $"{name.Trim()}|{host?.Trim() ?? string.Empty}";
    private double _latencyWarningMs;
    private HashSet<string> _mutedGroups = new(StringComparer.OrdinalIgnoreCase);
    private Func<DateTimeOffset, bool>? _alertsSuppressed;

    /// <summary>Creates a tracker. The configuration can be replaced later with
    /// <see cref="Configure"/> (the monitor does so on every start).</summary>
    public TargetStatusTracker(double latencyWarningMs = 150,
        IEnumerable<string>? mutedGroups = null, Func<DateTimeOffset, bool>? alertsSuppressed = null) =>
        Configure(latencyWarningMs, mutedGroups, alertsSuppressed);

    /// <summary>Replaces the alert configuration. Recorded snapshots are kept;
    /// the new values apply from the next applied outcome onwards.</summary>
    public void Configure(double latencyWarningMs, IEnumerable<string>? mutedGroups = null,
        Func<DateTimeOffset, bool>? alertsSuppressed = null)
    {
        lock (_sync)
        {
            _latencyWarningMs = latencyWarningMs > 0 ? latencyWarningMs : 150;
            _mutedGroups = NormalizeGroups(mutedGroups);
            _alertsSuppressed = alertsSuppressed;
        }
    }

    /// <summary>The status a single probe outcome implies: Down when
    /// unreachable, Warning when reachable but slower than the warning
    /// threshold, otherwise Ok. A reachable outcome without a latency
    /// measurement counts as Ok.</summary>
    public static TargetStatus StatusFromOutcome(bool reachable, double? latencyMs, double latencyWarningMs) =>
        !reachable ? TargetStatus.Down
        : latencyMs is { } latency && latency > latencyWarningMs ? TargetStatus.Warning
        : TargetStatus.Ok;

    /// <summary>The worst of a set of statuses (highest severity wins).
    /// An empty set is <see cref="TargetStatus.Unknown"/>.</summary>
    public static TargetStatus WorstOf(IEnumerable<TargetStatus> statuses)
    {
        var worst = TargetStatus.Unknown;
        foreach (var status in statuses)
            if (status > worst) worst = status;
        return worst;
    }

    /// <summary>True when <paramref name="group"/> is in the muted list
    /// (trimmed, case-insensitive). Blank groups are never muted.</summary>
    public static bool IsGroupMuted(string? group, IEnumerable<string>? mutedGroups)
    {
        if (string.IsNullOrWhiteSpace(group) || mutedGroups is null) return false;
        var wanted = group.Trim();
        foreach (var muted in mutedGroups)
            if (!string.IsNullOrWhiteSpace(muted)
                && string.Equals(muted.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// The standard maintenance-window check, mirroring how the GUI wires the
    /// single-target engine (MonitoringViewModel): the timestamp is converted
    /// to local wall-clock time and tested against the configured windows via
    /// <see cref="MaintenanceSchedule.IsSuppressed"/> — the shared pure helper
    /// in Core, reused here rather than copied.
    /// </summary>
    public static bool IsMaintenanceSuppressed(DateTimeOffset timestamp,
        IReadOnlyList<MaintenanceWindow>? windows) =>
        MaintenanceSchedule.IsSuppressed(
            TimeZoneInfo.ConvertTime(timestamp, TimeZoneInfo.Local), windows);

    /// <summary>Seeds an <see cref="TargetStatus.Unknown"/> snapshot for a target
    /// that has none yet, so the grid can show every configured target before
    /// its first probe completes. Existing state is never reset.</summary>
    public TargetStatusSnapshot RegisterTarget(MonitorTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var name = DisplayName(target);
        var key = KeyFor(name, target.Host);
        lock (_sync)
        {
            if (_byName.TryGetValue(key, out var existing)) return existing;
            var snapshot = new TargetStatusSnapshot(name, target.Host?.Trim() ?? string.Empty,
                target.Group?.Trim() ?? string.Empty, TargetStatus.Unknown, null, null, 0);
            _byName[key] = snapshot;
            return snapshot;
        }
    }

    /// <summary>Seeds every target in <paramref name="targets"/>; see <see cref="RegisterTarget"/>.</summary>
    public void RegisterTargets(IEnumerable<MonitorTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        foreach (var target in targets)
            if (target is not null) RegisterTarget(target);
    }

    /// <summary>Applies one probe outcome for <paramref name="target"/> and
    /// returns the transition, including the alert decision.</summary>
    public TargetTransition Apply(MonitorTarget target, TargetProbeOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Apply(DisplayName(target), target.Host, target.Group, target.Kind,
            target.AlertsEnabled, outcome);
    }

    /// <summary>Applies one probe outcome for a target described by its parts
    /// (the overload tests and non-settings callers use).</summary>
    public TargetTransition Apply(string name, string? host, string? group,
        MonitorTargetKind kind, bool alertsEnabled, TargetProbeOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var displayName = string.IsNullOrWhiteSpace(name) ? (host?.Trim() ?? string.Empty) : name.Trim();
        var cleanHost = host?.Trim() ?? string.Empty;
        var cleanGroup = group?.Trim() ?? string.Empty;
        var key = KeyFor(displayName, cleanHost);
        lock (_sync)
        {
            _byName.TryGetValue(key, out var stored);
            var previous = stored ?? new TargetStatusSnapshot(displayName, cleanHost, cleanGroup,
                TargetStatus.Unknown, null, null, 0);
            var status = StatusFromOutcome(outcome.Reachable, outcome.LatencyMs, _latencyWarningMs);
            var current = new TargetStatusSnapshot(displayName, cleanHost, cleanGroup, status,
                outcome.LatencyMs, outcome.Timestamp,
                outcome.Reachable ? 0 : previous.ConsecutiveFailures + 1);
            _byName[key] = current;

            var changed = previous.Status != current.Status;
            var alert = changed ? BuildAlert(previous, current, kind, alertsEnabled, outcome) : null;
            return new TargetTransition(previous, current, changed, alert is not null, alert);
        }
    }

    /// <summary>Decides the alert for a status change and builds it, or returns
    /// null when the change is not alertable or is suppressed. Caller holds the lock.</summary>
    private NetworkEvent? BuildAlert(TargetStatusSnapshot previous, TargetStatusSnapshot current,
        MonitorTargetKind kind, bool alertsEnabled, TargetProbeOutcome outcome)
    {
        var intoDown = current.Status == TargetStatus.Down;
        var recovery = previous.Status == TargetStatus.Down && current.Status == TargetStatus.Ok;
        if (!intoDown && !recovery) return null;
        if (!alertsEnabled) return null;
        if (_mutedGroups.Contains(current.Group)) return null;
        if (_alertsSuppressed is not null && _alertsSuppressed(outcome.Timestamp)) return null;

        var category = kind == MonitorTargetKind.Http ? EventCategory.Http : EventCategory.Connectivity;
        var label = string.IsNullOrWhiteSpace(current.Host) || current.Host == current.Name
            ? $"'{current.Name}'" : $"'{current.Name}' ({current.Host})";
        if (intoDown)
        {
            var detail = outcome.Error is { Length: > 0 } error ? $" Probe error: {error}" : string.Empty;
            var message = $"Target {label} is down.{detail}";
            return new NetworkEvent(outcome.Timestamp, category, EventSeverity.Critical,
                current.Name, message, message);
        }
        var recovered = $"Target {label} recovered.";
        return new NetworkEvent(outcome.Timestamp, category, EventSeverity.Informational,
            current.Name, recovered, recovered);
    }

    /// <summary>The current snapshot for one target (by display name,
    /// case-insensitive), or null when the target was never registered or
    /// probed. When several targets share the display name (finding 13),
    /// this returns the first match — use
    /// <see cref="GetSnapshot(string, string?)"/> for an exact target.</summary>
    public TargetStatusSnapshot? GetSnapshot(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_sync)
        {
            return _byName.Values.FirstOrDefault(s =>
                string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The current snapshot for the exact target identified by
    /// display name + host (both trimmed, case-insensitive).</summary>
    public TargetStatusSnapshot? GetSnapshot(string name, string? host)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_sync) { return _byName.TryGetValue(KeyFor(name, host), out var snapshot) ? snapshot : null; }
    }

    /// <summary>Every known target's snapshot, ordered by group then name —
    /// the row set for the grid UI.</summary>
    public IReadOnlyList<TargetStatusSnapshot> GetSnapshots()
    {
        lock (_sync)
        {
            return _byName.Values
                .OrderBy(s => s.Group, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    /// <summary>Worst-of status for one group (trimmed, case-insensitive).
    /// A group with no known targets is <see cref="TargetStatus.Unknown"/>.</summary>
    public TargetStatus GetGroupStatus(string? group)
    {
        var wanted = group?.Trim() ?? string.Empty;
        lock (_sync)
        {
            return WorstOf(_byName.Values
                .Where(s => string.Equals(s.Group, wanted, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Status));
        }
    }

    /// <summary>Worst-of status per group, keyed by the group name as recorded
    /// (empty string for ungrouped targets).</summary>
    public IReadOnlyDictionary<string, TargetStatus> GetGroupStatuses()
    {
        lock (_sync)
        {
            var result = new Dictionary<string, TargetStatus>(StringComparer.OrdinalIgnoreCase);
            foreach (var snapshot in _byName.Values)
            {
                result.TryGetValue(snapshot.Group, out var worst);
                result[snapshot.Group] = snapshot.Status > worst ? snapshot.Status : worst;
            }
            return result;
        }
    }

    /// <summary>Drops the recorded state of every target NOT in
    /// <paramref name="targets"/> (matched by the name+host composite,
    /// trimmed, case-insensitive), keeping the live state of the targets
    /// that remain (v2.6.0). Used when new settings are applied to a
    /// running monitor: without it, a target removed in Settings kept its
    /// snapshot (and its group rollup / outage correlation input) forever
    /// as a zombie row.</summary>
    public void RetainTargets(IEnumerable<MonitorTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
            if (target is not null) keep.Add(KeyFor(DisplayName(target), target.Host));
        lock (_sync)
        {
            foreach (var key in _byName.Keys.ToArray())
                if (!keep.Contains(key)) _byName.Remove(key);
        }
    }

    /// <summary>Drops all recorded state (targets return to never-seen).</summary>
    public void Reset()
    {
        lock (_sync) { _byName.Clear(); }
    }

    /// <summary>The name a target is tracked and displayed under: its configured
    /// name, falling back to the host when the name is blank.</summary>
    public static string DisplayName(MonitorTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return !string.IsNullOrWhiteSpace(target.Name) ? target.Name.Trim()
            : target.Host?.Trim() ?? string.Empty;
    }

    private static HashSet<string> NormalizeGroups(IEnumerable<string>? groups)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (groups is not null)
            foreach (var group in groups)
                if (!string.IsNullOrWhiteSpace(group)) set.Add(group.Trim());
        return set;
    }
}
