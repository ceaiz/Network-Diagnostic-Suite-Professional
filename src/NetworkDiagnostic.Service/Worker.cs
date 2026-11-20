using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.Service;

/// <summary>
/// The service worker (v2.2.0): runs the monitoring stack with no UI and no
/// logged-on user. It wires engine/multi-target alerts to the notification
/// service exactly like the GUI shell does, starts the engines, Telegram
/// /status, the web dashboard, the device watcher and scheduled speed tests
/// according to the shared settings, and reconciles the toggleable pieces
/// when the settings file changes. Every start/stop/failure is written to the
/// host logger AND the diagnostics log — no silent catches.
/// </summary>
public sealed class Worker : BackgroundService
{
    private readonly ISettingsService _settings;
    private readonly ISessionStore _sessions;
    private readonly MonitoringEngine _engine;
    private readonly MultiTargetMonitor _multiTarget;
    private readonly INotificationService _notifications;
    private readonly IEventRecorder _events;
    private readonly TelegramStatusService _telegram;
    private readonly LanDiscoveryService _scanner;
    private readonly SpeedTestService _speedTest;
    private readonly HistoryTrendRepository _history;
    private readonly AppDiagnosticsLog _diagnostics;
    private readonly ILogger<Worker> _logger;

    private long _sessionId;
    private DashboardHttpServer? _dashboard;
    private string? _dashboardCertThumbprint;
    private readonly SemaphoreSlim _dashboardSync = new(1, 1);

    public Worker(ISettingsService settings, ISessionStore sessions, MonitoringEngine engine,
        MultiTargetMonitor multiTarget, INotificationService notifications, IEventRecorder events,
        TelegramStatusService telegram, LanDiscoveryService scanner, SpeedTestService speedTest,
        HistoryTrendRepository history, AppDiagnosticsLog diagnostics, ILogger<Worker> logger)
    {
        _settings = settings; _sessions = sessions; _engine = engine; _multiTarget = multiTarget;
        _notifications = notifications; _events = events; _telegram = telegram; _scanner = scanner;
        _speedTest = speedTest; _history = history; _diagnostics = diagnostics; _logger = logger;
    }

    private void Log(string category, string message)
    {
        _logger.LogInformation("{Message}", message);
        _diagnostics.Add(category, message);
    }

    private void LogFailure(string category, string operation, Exception ex)
    {
        _logger.LogWarning(ex, "{Operation} failed.", operation);
        _diagnostics.Add(category, $"{operation} failed: {ex.Message}");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Log(DiagnosticsCategories.Service, "Network Diagnostic Monitor service starting.");
        _settings.SettingsChanged += OnSettingsChanged;

        // Alert pipeline: identical wiring to the GUI shell (App.xaml.cs),
        // minus the sound (session 0 has no audio session to play it in).
        _engine.AlertRaised += (_, alert) =>
        {
            Log(DiagnosticsCategories.Notifications, "Engine alert raised: " + alert.Message);
            _notifications.Notify(alert);
        };
        _multiTarget.TargetAlertRaised += (_, alert) =>
        {
            Log(DiagnosticsCategories.Notifications, "Multi-target alert raised: " + alert.Message);
            _notifications.Notify(alert);
        };
        _engine.Faulted += (_, ex) => LogFailure(DiagnosticsCategories.Service, "Monitoring engine fault", ex);
        _multiTarget.Faulted += (_, ex) => LogFailure(DiagnosticsCategories.MultiTarget, "Multi-target monitor fault", ex);

        try { await StartEngineAsync(stoppingToken); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Service, "Monitoring engine start", ex); }

        try { await StartMultiTargetAsync(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.MultiTarget, "Multi-target monitor start", ex); }

        try { SyncTelegram(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Telegram, "Telegram /status sync", ex); }

        try { await SyncDashboardAsync(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Dashboard, "Dashboard sync", ex); }

        // Background loops: device watch + scheduled speed test. Each loop
        // re-reads settings every cycle, so saved changes apply live.
        var loops = Task.WhenAll(
            DeviceWatchLoopAsync(stoppingToken),
            SpeedTestLoopAsync(stoppingToken));
        try { await loops; }
        catch (OperationCanceledException) { /* normal shutdown */ }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Log(DiagnosticsCategories.Service, "Network Diagnostic Monitor service stopping.");
        _settings.SettingsChanged -= OnSettingsChanged;
        try { await StopDashboardAsync(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Dashboard, "Dashboard stop", ex); }
        try { await _telegram.StopAsync(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Telegram, "Telegram /status stop", ex); }
        try { await _multiTarget.StopAsync(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.MultiTarget, "Multi-target monitor stop", ex); }
        try
        {
            if (_engine.State != MonitoringState.Stopped) await _engine.StopAsync();
            if (_sessionId > 0)
            {
                await _sessions.CompleteSessionAsync(_sessionId, null, "Service monitor session ended.");
                _sessionId = 0;
            }
        }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Service, "Monitoring engine stop", ex); }
        await base.StopAsync(cancellationToken);
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        // Toggleable pieces follow a save immediately; the loops pick up the
        // rest (intervals, watcher, speed schedule) on their next cycle.
        try { SyncTelegram(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Telegram, "Telegram /status sync", ex); }
        _ = Task.Run(async () =>
        {
            try { await SyncDashboardAsync(); }
            catch (Exception ex) { LogFailure(DiagnosticsCategories.Dashboard, "Dashboard sync", ex); }
        });
    }

    // ── Monitoring engine ──────────────────────────────────────────────────

    private async Task StartEngineAsync(CancellationToken ct)
    {
        if (_engine.State != MonitoringState.Stopped) return;
        var settings = _settings.Current;
        var config = MonitoringProfiles.Resolve(settings);
        var gateway = config.GatewayTarget;
        _sessionId = await _sessions.CreateSessionAsync(
            $"Service monitor {DateTime.Now:yyyy-MM-dd HH:mm}", "monitor",
            gateway is null ? "Gateway: auto (service)" : $"Gateway: {gateway} (service)");
        await _engine.StartAsync(gateway,
            config.IntervalSeconds ?? settings.MonitorIntervalSeconds,
            config.LatencyWarningMs, config.LossWarningPercent, config.JitterWarningMs,
            _sessionId,
            new ProbeTargets
            {
                InternetHost = config.InternetHost,
                DnsName = config.DnsName,
                HttpUrl = config.HttpUrl
            },
            alertRepeatMinutes: settings.AlertRepeatMinutes,
            alertsSuppressed: ts => MaintenanceSchedule.IsSuppressed(
                TimeZoneInfo.ConvertTime(ts, TimeZoneInfo.Local), settings.MaintenanceWindows),
            externalCt: ct);
        Log(DiagnosticsCategories.Service, "Monitoring engine started (service session " + _sessionId + ").");
    }

    private async Task StopEngineAsync()
    {
        if (_engine.State == MonitoringState.Stopped) return;
        await _engine.StopAsync();
        if (_sessionId > 0)
        {
            await _sessions.CompleteSessionAsync(_sessionId, null, "Service monitor session ended.");
            _sessionId = 0;
        }
        Log(DiagnosticsCategories.Service, "Monitoring engine stopped.");
    }

    private async Task StartMultiTargetAsync()
    {
        if (_multiTarget.State != MonitoringState.Stopped) return;
        var gate = MultiTargetGate.Evaluate(_settings.Current);
        if (!gate.CanStart)
        {
            Log(DiagnosticsCategories.MultiTarget, "Multi-target monitor not started: " + gate.Reason);
            return;
        }
        await _multiTarget.StartAsync(_settings.Current);
        Log(DiagnosticsCategories.MultiTarget, "Multi-target monitor started.");
    }

    // ── Telegram /status ───────────────────────────────────────────────────

    private void SyncTelegram()
    {
        if (_settings.Current.TelegramStatusCommandsEnabled)
        {
            if (!_telegram.IsRunning)
            {
                _telegram.Start();
                Log(DiagnosticsCategories.Telegram, "Telegram /status polling started.");
            }
        }
        else if (_telegram.IsRunning)
        {
            _ = _telegram.StopAsync();
            Log(DiagnosticsCategories.Telegram, "Telegram /status polling stopped.");
        }
    }

    // ── Web dashboard ──────────────────────────────────────────────────────
    // The server is Core's DashboardHttpServer, as in the GUI. The rich SPA
    // assets (DashboardAssets) live in the GUI project, which the service must
    // not reference — so the service serves a minimal built-in status page
    // instead of the full SPA. Snapshot/topology JSON, token auth, LAN and
    // HTTPS options are honoured the same way.

    private const string ServiceDashboardHtml = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8">
        <title>Network Diagnostic Monitor (service)</title></head>
        <body style="font-family:Segoe UI,system-ui,sans-serif;background:#10161F;color:#E7EEF7;padding:24px">
        <h1>Network Diagnostic Monitor — service host</h1>
        <p>This dashboard is served by the Windows Service host. Live data is at
        <a href="/api/snapshot" style="color:#5CA9EC">/api/snapshot</a>; the full
        interactive dashboard is served by the desktop app when it runs.</p>
        </body></html>
        """;

    private async Task SyncDashboardAsync()
    {
        await _dashboardSync.WaitAsync();
        try
        {
            var settings = _settings.Current;
            if (!settings.DashboardEnabled)
            {
                await StopDashboardLockedAsync();
                return;
            }
            if (_dashboard is { IsRunning: true }) return; // port/scheme changes need a service restart

            var port = settings.DashboardPort is >= 1024 and <= 65535 ? settings.DashboardPort : 8787;
            if (settings.DashboardUseHttps)
            {
                var appData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NetworkDiagnosticSuiteProfessional");
                (_dashboardCertThumbprint, _) = DashboardCertificate.EnsureCertificate(appData);
            }
            var server = new DashboardHttpServer(new DashboardServerOptions
            {
                Port = port,
                UseHttps = settings.DashboardUseHttps,
                RequireToken = settings.RequireDashboardToken,
                AccessToken = DashboardHttpServer.GenerateAccessToken(),
                ReadOnlyToken = DashboardHttpServer.GenerateAccessToken(),
                AllowLanAccess = settings.DashboardAllowLan,
                Html = ServiceDashboardHtml,
                SnapshotProvider = _ => Task.FromResult<object?>(new
                {
                    monitoring = new
                    {
                        state = _engine.State.ToString(),
                        multiTargetState = _multiTarget.State.ToString(),
                        targets = _multiTarget.Snapshots.Select(t => new
                        {
                            t.Name, t.Host, status = t.Status.ToString(), latencyMs = t.LastLatencyMs
                        })
                    },
                    about = new { host = "service", version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0" }
                }),
                TopologyProvider = _ => Task.FromResult<object?>(new
                {
                    nodes = Array.Empty<object>(),
                    edges = Array.Empty<object>()
                }),
                StartMonitoring = async ct =>
                {
                    try { await StartEngineAsync(ct); return (true, (string?)null); }
                    catch (Exception ex) { return (false, ex.Message); }
                },
                StopMonitoring = async _ =>
                {
                    try { await StopEngineAsync(); return (true, (string?)null); }
                    catch (Exception ex) { return (false, ex.Message); }
                },
                Log = message => _diagnostics.Add(DiagnosticsCategories.Dashboard, message)
            });
            try
            {
                server.Start();
            }
            catch (Exception ex)
            {
                var guidance = settings.DashboardUseHttps && _dashboardCertThumbprint is not null
                    ? " HTTPS binding commands: " + string.Join(" ",
                        DashboardCertificate.BuildNetshCommands(_dashboardCertThumbprint, port))
                      + " — run once from an elevated prompt."
                    : "";
                LogFailure(DiagnosticsCategories.Dashboard, "Dashboard start", ex);
                _diagnostics.Add(DiagnosticsCategories.Dashboard, "Dashboard start guidance:" + guidance);
                return;
            }
            _dashboard = server;
            Log(DiagnosticsCategories.Dashboard, "Dashboard started at " + server.Url);
        }
        finally { _dashboardSync.Release(); }
    }

    private async Task StopDashboardAsync()
    {
        await _dashboardSync.WaitAsync();
        try { await StopDashboardLockedAsync(); }
        finally { _dashboardSync.Release(); }
    }

    private async Task StopDashboardLockedAsync()
    {
        var server = _dashboard;
        _dashboard = null;
        if (server is { IsRunning: true })
        {
            await server.StopAsync();
            Log(DiagnosticsCategories.Dashboard, "Dashboard stopped.");
        }
    }

    // ── Device watch ───────────────────────────────────────────────────────

    private async Task DeviceWatchLoopAsync(CancellationToken ct)
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NetworkDiagnosticSuiteProfessional");
        Directory.CreateDirectory(appData);
        var baseline = new DeviceBaseline(Path.Combine(appData, "device-baseline.json"));
        var watcher = new LanDeviceWatcher(
            token => _scanner.ScanAsync(_settings.Current.Discovery ?? new DiscoverySettings(), token),
            baseline, _events, _notifications, _diagnostics);
        while (!ct.IsCancellationRequested)
        {
            var settings = _settings.Current;
            if (settings.DeviceWatchEnabled)
            {
                try
                {
                    var result = await watcher.PollOnceAsync(
                        settings.Discovery?.AlertOnNewDevice ?? true, ct);
                    Log(DiagnosticsCategories.Discovery,
                        $"Device watch poll: {result.Joined} joined, {result.Left} left.");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { LogFailure(DiagnosticsCategories.Discovery, "Device watch poll", ex); }
            }
            var delay = Math.Clamp(settings.Discovery?.WatchIntervalSeconds ?? 300, 60, 86400);
            try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    // ── Scheduled speed test + baseline drop alerts ────────────────────────
    // ScheduledRunService lives in the GUI project, so the service implements
    // the same due-check here directly: measure on ScheduledIntervalHours,
    // record into the shared SQLite history, and evaluate the pure
    // SpeedQualityEvaluator against the previous successful runs.

    private async Task SpeedTestLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RunScheduledSpeedTestOnceAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { LogFailure(DiagnosticsCategories.SpeedTest, "Scheduled speed test", ex); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunScheduledSpeedTestOnceAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        var speed = settings.SpeedTest;
        if (speed is not { ScheduledEnabled: true }) return;

        if (speed.ScheduledIntervalHours > 0)
        {
            var recent = await _history.GetSpeedTestsAsync(
                DateTimeOffset.UtcNow.AddHours(-speed.ScheduledIntervalHours),
                DateTimeOffset.UtcNow, limit: 1);
            if (recent.Count > 0) return; // still inside the interval
        }

        // Baseline history BEFORE this run: the newest successful rows.
        var history = await _history.GetSpeedTestsAsync(
            DateTimeOffset.UtcNow.AddDays(-90), DateTimeOffset.UtcNow, limit: 500);
        var previous = history
            .Where(r => r.Error is null && (r.DownloadMbps > 0 || r.UploadMbps > 0))
            .OrderByDescending(r => r.TimestampUtc)
            .Select(r => new SpeedTestPoint(r.TimestampUtc, r.DownloadMbps ?? 0, r.UploadMbps ?? 0))
            .ToList();

        var result = await _speedTest.MeasureAsync(speed, ct);
        await _history.RecordSpeedTestAsync(result.TimestampUtc, result.DownloadMbps,
            result.UploadMbps, result.LatencyMs, result.ServerUrl, result.Error);
        Log(DiagnosticsCategories.SpeedTest,
            $"Scheduled speed test: {result.DownloadMbps:F1} down / {result.UploadMbps:F1} up Mbps.");

        if (result.Error is null)
        {
            var drop = SpeedQualityEvaluator.Evaluate(previous,
                new SpeedTestPoint(result.TimestampUtc, result.DownloadMbps, result.UploadMbps), speed);
            if (drop is not null)
            {
                await _events.RecordAsync(drop);
                _notifications.Notify(drop);
                Log(DiagnosticsCategories.SpeedTest, "Speed quality drop alert: " + drop.Message);
            }
        }
    }
}
