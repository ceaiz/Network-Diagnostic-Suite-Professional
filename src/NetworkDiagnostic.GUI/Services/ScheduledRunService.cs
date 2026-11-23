using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Background scheduler for the opt-in scheduled diagnostics (v1.8.0). While
/// the app runs it checks the schedule every 30 s; when a run is due it
/// executes a Quick or Full diagnostic through the orchestrator and, when
/// configured, exports a Technical report for the run's session into a fresh
/// Exports run folder. The attempt timestamp is persisted in settings
/// (Scheduling.LastRunUtc) even when the run fails, so a broken target retries
/// next interval instead of every tick. Start is unconditional — the service
/// itself no-ops while scheduling is disabled, so toggling the setting takes
/// effect without an app restart. All faults are logged and swallowed: the
/// scheduler must never take the app down.
/// </summary>
public sealed class ScheduledRunService : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

    private readonly DiagnosticOrchestrator _orchestrator;
    private readonly ReportService _reports;
    private readonly SpeedTestService? _speedTest;
    private readonly HistoryTrendRepository? _history;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly ILogger<ScheduledRunService> _logger;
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
    private int _running;

    public ScheduledRunService(DiagnosticOrchestrator orchestrator, ReportService reports,
        ISettingsService settings, IUiNotifier notifier, ILogger<ScheduledRunService> logger,
        SpeedTestService? speedTest = null, HistoryTrendRepository? history = null)
    {
        _orchestrator = orchestrator; _reports = reports; _settings = settings;
        _notifier = notifier; _logger = logger;
        _speedTest = speedTest; _history = history;
    }

    /// <summary>
    /// Scheduled speed test (v2.0.0): when <see cref="SpeedTestSettings.ScheduledEnabled"/>
    /// is on and at least <see cref="SpeedTestSettings.ScheduledIntervalHours"/> hours
    /// have passed since the last recorded speed test (per the SQLite store; an
    /// interval of 0 means every scheduled run), measures once and records the
    /// result. Fully guarded — a speed-test failure never fails the scheduled run.
    /// </summary>
    private async Task RunScheduledSpeedTestAsync(AppSettings settings, CancellationToken ct)
    {
        var speed = settings.SpeedTest;
        if (speed is not { ScheduledEnabled: true } || _speedTest is null) return;
        try
        {
            if (speed.ScheduledIntervalHours > 0 && _history is not null)
            {
                var recent = await _history.GetSpeedTestsAsync(
                    DateTimeOffset.UtcNow.AddHours(-speed.ScheduledIntervalHours), DateTimeOffset.UtcNow, limit: 1);
                if (recent.Count > 0) return; // still inside the interval
            }
            var result = await _speedTest.MeasureAsync(speed, ct);
            if (_history is not null)
                await _history.RecordSpeedTestAsync(result.TimestampUtc, result.DownloadMbps,
                    result.UploadMbps, result.LatencyMs, result.ServerUrl, result.Error);
            _logger.LogInformation("Scheduled speed test: {Down:F1} down / {Up:F1} up Mbps.",
                result.DownloadMbps, result.UploadMbps);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.LogWarning(ex, "Scheduled speed test failed."); }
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
        while (!ct.IsCancellationRequested)
        {
            try { await TickAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "Scheduled diagnostics tick failed."); }
            try { await Task.Delay(TickInterval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        var schedule = settings.Scheduling;
        if (schedule is { UseTaskScheduler: true }) return; // owned by Windows Task Scheduler
        if (!SchedulePlanner.IsDue(schedule, DateTimeOffset.UtcNow)) return;
        await RunOnceAsync(ct);
    }

    /// <summary>
    /// Performs one scheduled run right now, regardless of due-ness (v1.9.0):
    /// used by the in-app timer when a run is due and by the headless
    /// --scheduled-run entry point that Windows Task Scheduler launches while
    /// the app is closed. The attempt timestamp is persisted even on failure.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        var schedule = settings.Scheduling ?? new SchedulingSettings();
        if (Interlocked.Exchange(ref _running, 1) == 1) return; // a run is already in flight
        try
        {
            var full = string.Equals(schedule.RunKind, "Full", StringComparison.OrdinalIgnoreCase);
            var target = string.IsNullOrWhiteSpace(schedule.Target) ? null : schedule.Target.Trim();
            var options = full
                ? DiagnosticRunOptions.Full(settings, target)
                : DiagnosticRunOptions.Quick(settings, target);
            options = options with { SessionName = $"Scheduled {options.SessionName}" };
            _logger.LogInformation("Running scheduled {Kind} diagnostic.", full ? "Full" : "Quick");
            var outcome = await _orchestrator.RunAsync(options, ct);
            await RunScheduledSpeedTestAsync(settings, ct);

            if (schedule.ExportReport)
            {
                var run = OutputPaths.NewRunFolder(configuredRoot: settings.ReportDirectory);
                var dir = OutputPaths.EnsureSection(run, ExportSection.Reports);
                await _reports.GenerateAsync(new ReportRequest("Technical",
                    $"Scheduled {(full ? "Full" : "Quick")} diagnostic report",
                    ReportSection.All, outcome.SessionId, [], dir), ct);
                OutputPaths.WriteRunManifest(run, "Scheduled diagnostic report (Reports section)", AppVersion.Value);
            }
            _notifier.ShowToast(
                $"Scheduled {(full ? "Full" : "Quick")} diagnostic finished (score {outcome.QualityScore}/100).", "Good");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scheduled diagnostic run failed.");
            _notifier.ShowToast("Scheduled diagnostic failed: " + ex.Message, "Warning");
        }
        finally
        {
            // Record the attempt even on failure — otherwise a persistently
            // failing target would retry every tick instead of every interval.
            try
            {
                var current = _settings.Current;
                (current.Scheduling ??= new SchedulingSettings()).LastRunUtc = DateTimeOffset.UtcNow;
                _settings.Save(current);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not persist the scheduled-run timestamp."); }
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
