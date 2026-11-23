using System.IO;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Periodic new-device watcher host (v2.2.0): while the app runs it polls
/// <see cref="LanDeviceWatcher"/> on the discovery watch interval, but only
/// when <see cref="AppSettings.DeviceWatchEnabled"/> is on — the loop itself
/// re-reads the setting every cycle, so toggling it in Settings takes effect
/// without a restart (the same shape as <see cref="ScheduledRunService"/>).
/// The baseline file is exactly the one the Tools page uses
/// (%AppData%\NetworkDiagnosticSuiteProfessional\device-baseline.json), so the
/// manual scan and the watcher share one known-device baseline. All faults are
/// logged (file logger + diagnostics log) and swallowed: the watcher must
/// never take the app down.
/// </summary>
public sealed class DeviceWatchService : IDisposable
{
    private readonly LanDiscoveryService _scanner;
    private readonly IEventRecorder _events;
    private readonly INotificationService _notifications;
    private readonly ISettingsService _settings;
    private readonly AppDiagnosticsLog _diagnostics;
    private readonly ILogger<DeviceWatchService> _logger;
    private readonly LanDeviceWatcher _watcher;
    private CancellationTokenSource? _cts;

    // v2.4.0 (Phase 0, CA1001): owns the loop CTS. DI singleton — the
    // container disposes it at shutdown, after ExitCleanup has stopped the
    // loop; cancelling here is the belt-and-braces path.
    public void Dispose()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _cts?.Dispose(); } catch (ObjectDisposedException) { }
        _cts = null;
    }
    private Task? _loop;

    public DeviceWatchService(LanDiscoveryService scanner, IEventRecorder events,
        INotificationService notifications, ISettingsService settings,
        AppDiagnosticsLog diagnostics, ILogger<DeviceWatchService> logger)
    {
        _scanner = scanner; _events = events; _notifications = notifications;
        _settings = settings; _diagnostics = diagnostics; _logger = logger;

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NetworkDiagnosticSuiteProfessional");
        Directory.CreateDirectory(appData);
        var baseline = new DeviceBaseline(Path.Combine(appData, "device-baseline.json"));
        // The scan delegate reads the CURRENT discovery settings on every poll,
        // so a saved subnet override / timeout applies to the next cycle.
        _watcher = new LanDeviceWatcher(
            ct => _scanner.ScanAsync(_settings.Current.Discovery ?? new DiscoverySettings(), ct),
            baseline, _events, _notifications, _diagnostics);
    }

    public bool IsRunning => _loop is { IsCompleted: false };

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _loop = RunLoopAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        var cts = _cts; var loop = _loop;
        _cts = null; _loop = null;
        if (cts is null) return;
        cts.Cancel();
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception) { /* shutdown path: nothing useful left to report */ }
        }
        cts.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var wasEnabled = false;
        while (!ct.IsCancellationRequested)
        {
            var settings = _settings.Current;
            var enabled = settings.DeviceWatchEnabled;
            if (enabled && !wasEnabled)
                _diagnostics.Add(DiagnosticsCategories.Discovery, "Device watch started.");
            if (!enabled && wasEnabled)
                _diagnostics.Add(DiagnosticsCategories.Discovery, "Device watch stopped.");
            wasEnabled = enabled;

            if (enabled)
            {
                try
                {
                    var result = await _watcher.PollOnceAsync(
                        settings.Discovery?.AlertOnNewDevice ?? true, ct);
                    _logger.LogInformation(
                        "Device watch poll: {Joined} joined, {Left} left, baseline initialized: {Initialized}.",
                        result.Joined, result.Left, result.BaselineInitialized);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Device watch poll failed.");
                    _diagnostics.Add(DiagnosticsCategories.Discovery, "Device watch poll failed: " + ex.Message);
                }
            }

            var intervalSeconds = Math.Clamp(settings.Discovery?.WatchIntervalSeconds ?? 300, 60, 86400);
            try { await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
