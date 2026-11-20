using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

public sealed record DeviceWatchResult(int Joined, int Left, bool BaselineInitialized);

/// <summary>Periodic LAN device watcher (v2.2.0): diffs each scan against the
/// persisted <see cref="DeviceBaseline"/>, records join/leave events and
/// notifies for new devices through the normal notification gate (it never
/// bypasses NotificationService's master-switch/channel gates).
/// The very first poll establishes the baseline silently.</summary>
public sealed class LanDeviceWatcher
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<DiscoveredDevice>>> _scan;
    private readonly DeviceBaseline _baseline;
    private readonly IEventRecorder? _events;
    private readonly INotificationService? _notifications;
    private readonly AppDiagnosticsLog? _diagnostics;
    private bool _hasPolled;

    public LanDeviceWatcher(
        Func<CancellationToken, Task<IReadOnlyList<DiscoveredDevice>>> scan,
        DeviceBaseline baseline,
        IEventRecorder? events,
        INotificationService? notifications,
        AppDiagnosticsLog? diagnostics = null)
    {
        _scan = scan ?? throw new ArgumentNullException(nameof(scan));
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _events = events;
        _notifications = notifications;
        _diagnostics = diagnostics;
    }

    public static LanDeviceWatcher CreateDefault(
        LanDiscoveryService scanner, DiscoverySettings settings, DeviceBaseline baseline,
        IEventRecorder? events, INotificationService? notifications, AppDiagnosticsLog? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        return new LanDeviceWatcher(ct => scanner.ScanAsync(settings, ct), baseline, events, notifications, diagnostics);
    }

    public static LanDeviceWatcher CreateDefault(
        LanDiscoveryService scanner, DeviceBaseline baseline,
        IEventRecorder? events, INotificationService? notifications, AppDiagnosticsLog? diagnostics = null)
        => CreateDefault(scanner, new DiscoverySettings(), baseline, events, notifications, diagnostics);

    public async Task<DeviceWatchResult> PollOnceAsync(bool alertOnNew, CancellationToken ct = default)
    {
        // Load() reloads from file; for an in-memory baseline (empty FilePath)
        // it would discard the in-memory set, so use Devices there instead.
        var baselineDevices = string.IsNullOrWhiteSpace(_baseline.FilePath) ? _baseline.Devices : _baseline.Load();
        var wasInitialized = _hasPolled
            || baselineDevices.Count > 0
            || (!string.IsNullOrWhiteSpace(_baseline.FilePath) && File.Exists(_baseline.FilePath));

        var current = await _scan(ct).ConfigureAwait(false) ?? [];
        var (newDevices, missingDevices) = DeviceBaseline.Diff(baselineDevices, current);
        var now = DateTimeOffset.UtcNow;

        int joined = 0, left = 0;
        if (wasInitialized)
        {
            foreach (var d in newDevices)
            {
                joined++;
                var ev = new NetworkEvent(now, EventCategory.Connectivity, EventSeverity.Warning, d.Ip,
                    $"New device joined the network: {d.Ip} ({d.Mac ?? "unknown MAC"}) {d.Hostname ?? string.Empty}".Trim(),
                    $"LAN discovery diff against the known-device baseline. MAC: {d.Mac ?? "unknown"}; Vendor: {d.Vendor ?? "unknown"}; Hostname: {d.Hostname ?? "unknown"}.");
                if (_events is not null) await _events.RecordAsync(ev).ConfigureAwait(false);
                if (alertOnNew) _notifications?.Notify(ev);
                _diagnostics?.Add(DiagnosticsCategories.Discovery, ev.Message);
            }
            foreach (var d in missingDevices)
            {
                left++;
                var ev = new NetworkEvent(now, EventCategory.Connectivity, EventSeverity.Informational, d.Ip,
                    $"Device left the network: {d.Ip} ({d.Mac ?? "unknown MAC"}) {d.Hostname ?? string.Empty}".Trim(),
                    $"Device was in the known-device baseline but is missing from the latest scan. MAC: {d.Mac ?? "unknown"}; Last seen: {d.LastSeenUtc:O}.");
                if (_events is not null) await _events.RecordAsync(ev).ConfigureAwait(false);
                if (alertOnNew) _notifications?.Notify(ev);
                _diagnostics?.Add(DiagnosticsCategories.Discovery, ev.Message);
            }
        }

        // Update baseline: Update() preserves FirstSeen for known devices; then
        // prune departed devices (Save of the present set) so a departure is
        // reported once, not on every poll.
        _baseline.Update(current);
        if (wasInitialized && missingDevices.Count > 0)
        {
            var present = _baseline.Devices.Where(b => !missingDevices.Any(m => DeviceBaseline.SameDevice(m, b))).ToList();
            _baseline.Save(present);
        }
        else if (!wasInitialized)
        {
            // Ensure a file-backed baseline is created even for an empty first
            // scan, so the next watcher instance knows it was initialized.
            _baseline.Save(_baseline.Devices);
        }
        _hasPolled = true;
        return new DeviceWatchResult(joined, left, wasInitialized);
    }
}
