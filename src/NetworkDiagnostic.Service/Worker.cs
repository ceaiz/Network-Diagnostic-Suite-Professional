using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.Service;

/// <summary>
/// The service worker (v2.2.0): runs the monitoring stack with no UI and no
/// logged-on user. It wires engine/multi-target alerts to the notification
/// service exactly like the GUI shell does, starts the engines,
/// the web dashboard, the device watcher and scheduled speed tests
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
    private readonly LanDiscoveryService _scanner;
    private readonly SpeedTestService _speedTest;
    private readonly HistoryTrendRepository _history;
    private readonly AppDiagnosticsLog _diagnostics;
    private readonly ILogger<Worker> _logger;
    // Dashboard providers (v2.3.0): the concrete event repository (recent-events
    // seed + EventRecorded feed), and the probe services for the SPA's quick tools — the
    // same provider surface the GUI's WebDashboardService wires, backed by the
    // engines/services this host already runs instead of view models.
    private readonly EventRepository _eventRepo;
    private readonly NetworkInventoryService _inventorySvc;
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly IHttpProbeService _http;

    private long _sessionId;
    private DashboardHttpServer? _dashboard;
    private string? _dashboardCertThumbprint;
    private readonly SemaphoreSlim _dashboardSync = new(1, 1);
    /// <summary>v2.9.0 (Part C, finding 15): serializes engine start/stop
    /// and settings-change handling — StartEngineAsync was check-then-act,
    /// so two concurrent dashboard "start" calls (or a settings race)
    /// could both create sessions and leak an orphan session row.</summary>
    private readonly SemaphoreSlim _engineSync = new(1, 1);

    // Live dashboard state, fed by the engine's SampleCollected and the event
    // repository's EventRecorded (mirrors MonitoringViewModel's running stats:
    // same buffers, same availability/EMA/stability formulas).
    private readonly object _dashSync = new();
    private readonly TimeSeriesBuffer _latSeries = new(6000);
    private readonly TimeSeriesBuffer _lossSeries = new(6000);
    private readonly TimeSeriesBuffer _jitSeries = new(6000);
    private readonly TimeSeriesBuffer _dnsSeries = new(6000);
    private readonly TimeSeriesBuffer _httpSeries = new(6000);
    private readonly List<MonitorSampleModel> _recentSamples = [];
    private readonly List<DashboardEventDto> _dashEvents = [];
    private int _sampleCount;
    private double _availabilityPercent = 100;
    private double _avgLatency;
    private double _stabilityScore;
    private volatile string? _publicIp;
    private DateTimeOffset _publicIpChecked = DateTimeOffset.MinValue;
    public Worker(ISettingsService settings, ISessionStore sessions, MonitoringEngine engine,
        MultiTargetMonitor multiTarget, INotificationService notifications, IEventRecorder events,
        LanDiscoveryService scanner, SpeedTestService speedTest,
        HistoryTrendRepository history, AppDiagnosticsLog diagnostics, ILogger<Worker> logger,
        EventRepository eventRepo, NetworkInventoryService inventorySvc,
        IPingService ping, IDnsService dns, IHttpProbeService http)
    {
        _settings = settings; _sessions = sessions; _engine = engine; _multiTarget = multiTarget;
        _notifications = notifications; _events = events; _scanner = scanner;
        _speedTest = speedTest; _history = history; _diagnostics = diagnostics; _logger = logger;
        _eventRepo = eventRepo; _inventorySvc = inventorySvc;
        _ping = ping; _dns = dns; _http = http;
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
        // Anomaly alerts (v2.6.0, Phase 2): same conversion + notification
        // path as the GUI shell — only opened/escalated records notify; the
        // engines already recorded every record as a network_event.
        void OnAnomalyRaised(object? sender, AnomalyRecord record)
        {
            if (!record.IsActive) return;
            var alert = AnomalyEventFactory.ToNetworkEvent(record);
            Log(DiagnosticsCategories.Notifications, "Anomaly raised: " + alert.Message);
            _notifications.Notify(alert);
        }
        _engine.AnomalyRaised += OnAnomalyRaised;
        _multiTarget.AnomalyRaised += OnAnomalyRaised;
        _engine.Faulted += (_, ex) => LogFailure(DiagnosticsCategories.Service, "Monitoring engine fault", ex);
        _multiTarget.Faulted += (_, ex) => LogFailure(DiagnosticsCategories.MultiTarget, "Multi-target monitor fault", ex);

        // Dashboard live state: engine samples feed the snapshot series/stats
        // and push an SSE broadcast; every recorded event joins the feed.
        _engine.SampleCollected += OnEngineSample;
        _events.EventRecorded += OnEventRecorded;
        try
        {
            var stored = await _eventRepo.QueryAsync(null, null, null, null, null, 30);
            lock (_dashSync)
                foreach (var e in stored) _dashEvents.Add(ToDashboardEvent(e));
        }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Dashboard, "Dashboard event seed", ex); }

        try { await StartEngineAsync(stoppingToken); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.Service, "Monitoring engine start", ex); }

        try { await StartMultiTargetAsync(); }
        catch (Exception ex) { LogFailure(DiagnosticsCategories.MultiTarget, "Multi-target monitor start", ex); }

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
        // v2.9.0 (finding 15): the whole handler runs under _engineSync so
        // two rapid saves cannot interleave dashboard sync / multi-target
        // apply / engine work against each other.
        _ = Task.Run(async () =>
        {
            await _engineSync.WaitAsync();
            try
            {
            try { await SyncDashboardAsync(); }
            catch (Exception ex) { LogFailure(DiagnosticsCategories.Dashboard, "Dashboard sync", ex); }
            // v2.6.0 (Phase 2 GUI-wiring leftover): the running multi-target
            // monitor is reconfigured through ApplySettingsAsync — the same
            // call the GUI's MonitoringViewModel.ApplyMultiTargetSettingsAsync
            // makes — so a save restarts a live session with the new targets/
            // interval (or stops it when the new settings disable it). When
            // no live session was applied to (the monitor is stopped), fall
            // back to the gated start, mirroring the startup path: a save
            // that newly enables multi-target monitoring starts it.
            try
            {
                if (await _multiTarget.ApplySettingsAsync(settings))
                    Log(DiagnosticsCategories.MultiTarget,
                        "Multi-target settings applied to the running monitor.");
                else
                    await StartMultiTargetAsync();
            }
            catch (Exception ex) { LogFailure(DiagnosticsCategories.MultiTarget, "Multi-target settings apply", ex); }
            }
            finally { _engineSync.Release(); }
        });
    }

    // ── Monitoring engine ──────────────────────────────────────────────────

    private async Task StartEngineAsync(CancellationToken ct)
    {
        // v2.9.0 (finding 15): the state check, session creation and
        // engine start are one serialized unit — concurrent callers can
        // no longer both pass the check and orphan a session.
        await _engineSync.WaitAsync(ct);
        try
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
        finally { _engineSync.Release(); }
    }

    private async Task StopEngineAsync()
    {
        await _engineSync.WaitAsync();
        try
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
        finally { _engineSync.Release(); }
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

    // ── Web dashboard ──────────────────────────────────────────────────────
    // The server is Core's DashboardHttpServer, as in the GUI. Since v2.3.0
    // the SPA assets (DashboardAssets) live in Core too, so this host serves
    // the FULL dashboard — same page, manifest, service worker and icon as
    // the desktop app — with every provider backed by the services running
    // here: snapshot from the engine's live samples, monitoring start/stop from the
    // engine, and quick tools from the probe services. Token auth, LAN and
    // HTTPS options are honoured the same way as in the GUI.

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
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NetworkDiagnosticSuiteProfessional");
            if (settings.DashboardUseHttps)
                (_dashboardCertThumbprint, _) = DashboardCertificate.EnsureCertificate(appData);
            // v2.9.0 (Part C, finding 1): the tokens used to be generated
            // fresh here and then THROWN AWAY — with RequireDashboardToken
            // on (the default) every /api/* and /events call in this host
            // answered 401 forever, because nobody could ever learn the
            // token. They are now persisted in the app-data directory,
            // reused across restarts, and the browser URL is logged once
            // at startup (the same credential model as the GUI's
            // BrowserUrl).
            var tokens = LoadOrCreateDashboardTokens(appData);
            var server = new DashboardHttpServer(new DashboardServerOptions
            {
                Port = port,
                UseHttps = settings.DashboardUseHttps,
                RequireToken = settings.RequireDashboardToken,
                AccessToken = tokens.Access,
                ReadOnlyToken = tokens.ReadOnly,
                AllowLanAccess = settings.DashboardAllowLan,
                WebAppManifest = DashboardAssets.Manifest,
                ServiceWorkerScript = DashboardAssets.ServiceWorker,
                PwaIconPng = DashboardAssets.IconPng,
                Html = DashboardAssets.ForLanguage(settings.DashboardLanguage),
                SnapshotProvider = BuildDashboardSnapshotAsync,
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
                RunProbe = RunDashboardProbeAsync,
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
            if (settings.RequireDashboardToken)
            {
                // The operator's only way in: the token URL, logged once
                // (host log + diagnostics). Treat it like a password.
                var browserUrl = server.Url + "?t=" + tokens.Access;
                _logger.LogInformation("Dashboard browser URL (keep private): {BrowserUrl}", browserUrl);
                Log(DiagnosticsCategories.Dashboard, "Dashboard browser URL (keep private): " + browserUrl);
            }
        }
        finally { _dashboardSync.Release(); }
    }

    private sealed record DashboardTokensFile(string Access, string ReadOnly);

    /// <summary>Loads the service host's persisted dashboard tokens, or
    /// generates and persists a fresh pair (v2.9.0, finding 1). A
    /// persistence failure is logged and the in-memory pair is still
    /// used — the dashboard works for this run and the URL above says
    /// what it is.</summary>
    private (string Access, string ReadOnly) LoadOrCreateDashboardTokens(string appData)
    {
        var path = Path.Combine(appData, "dashboard-service-tokens.json");
        try
        {
            if (File.Exists(path))
            {
                var stored = JsonSerializer.Deserialize<DashboardTokensFile>(File.ReadAllText(path));
                if (stored is { Access.Length: >= 16, ReadOnly.Length: >= 16 })
                    return (stored.Access, stored.ReadOnly);
            }
        }
        catch (Exception ex)
        {
            LogFailure(DiagnosticsCategories.Dashboard, "Dashboard token load", ex);
        }
        var fresh = (DashboardHttpServer.GenerateAccessToken(), DashboardHttpServer.GenerateAccessToken());
        try
        {
            Directory.CreateDirectory(appData);
            File.WriteAllText(path, JsonSerializer.Serialize(new DashboardTokensFile(fresh.Item1, fresh.Item2)));
        }
        catch (Exception ex)
        {
            LogFailure(DiagnosticsCategories.Dashboard, "Dashboard token persistence", ex);
        }
        return fresh;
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
        // v2.4.0 (Phase 0): the server owns a CTS (IDisposable since Phase 0);
        // release it with the stopped server instead of dropping the reference.
        server?.Dispose();
    }

    // ── Dashboard providers (v2.3.0) ───────────────────────────────────────
    // Same payload shapes as the GUI adapter (WebDashboardService): the SPA
    // consumes monitoring{state,sampleCount,availabilityPercent,avgLatencyMs,
    // stabilityScore}, about{version,runtime,publicIp}, events[{time,severity,
    // category,message}] and series{lat,loss,jit,dns,http} of [unixSeconds,
    // value] pairs.

    private void OnEngineSample(object? sender, MonitorSampleModel sample)
    {
        lock (_dashSync)
        {
            _sampleCount++;
            _latSeries.Add(sample.Timestamp, sample.InternetMs ?? 0);
            _lossSeries.Add(sample.Timestamp, sample.LossPercent ?? 0);
            if (sample.JitterMs.HasValue) _jitSeries.Add(sample.Timestamp, sample.JitterMs.Value);
            if (sample.DnsMs.HasValue) _dnsSeries.Add(sample.Timestamp, sample.DnsMs.Value);
            if (sample.HttpMs.HasValue) _httpSeries.Add(sample.Timestamp, sample.HttpMs.Value);
            var upSamples = (_availabilityPercent / 100.0) * (_sampleCount - 1);
            _availabilityPercent = (upSamples + (sample.InternetUp ? 1 : 0)) * 100.0 / _sampleCount;
            if (sample.InternetMs.HasValue)
                _avgLatency = _avgLatency == 0 ? sample.InternetMs.Value : _avgLatency * 0.9 + sample.InternetMs.Value * 0.1;
            _recentSamples.Add(sample);
            if (_recentSamples.Count > 300) _recentSamples.RemoveAt(0);
            _stabilityScore = StabilityCalculator.Compute(_recentSamples);
        }
        var server = _dashboard;
        if (server is { IsRunning: true })
            _ = BroadcastDashboardAsync(server);
    }

    private static async Task BroadcastDashboardAsync(DashboardHttpServer server)
    {
        try { await server.BroadcastAsync(); }
        catch (Exception) { /* a failed broadcast must never surface into the engine loop */ }
    }

    private void OnEventRecorded(object? sender, NetworkEvent e)
    {
        lock (_dashSync)
        {
            _dashEvents.Insert(0, ToDashboardEvent(e));
            while (_dashEvents.Count > 100) _dashEvents.RemoveAt(_dashEvents.Count - 1);
        }
    }

    private static DashboardEventDto ToDashboardEvent(NetworkEvent e) => new(
        e.Timestamp.ToUnixTimeSeconds(),
        // The SPA's badge CSS classes are Critical/Warning/Informational/Good.
        e.Severity == EventSeverity.Healthy ? "Good" : e.Severity.ToString(),
        e.Category.ToString(),
        e.Message);

    private Task<object?> BuildDashboardSnapshotAsync(CancellationToken ct)
    {
        RefreshPublicIpIfStale();
        int sampleCount; double availability, avgLatency, stability;
        DashboardEventDto[] events;
        Dictionary<string, double[][]> series;
        lock (_dashSync)
        {
            sampleCount = _sampleCount;
            availability = _availabilityPercent;
            avgLatency = _avgLatency;
            stability = _stabilityScore;
            events = [.. _dashEvents.Take(30)];
            series = new Dictionary<string, double[][]>
            {
                ["lat"] = Series(_latSeries),
                ["loss"] = Series(_lossSeries),
                ["jit"] = Series(_jitSeries),
                ["dns"] = Series(_dnsSeries),
                ["http"] = Series(_httpSeries)
            };
        }
        return Task.FromResult<object?>(new
        {
            monitoring = new
            {
                state = _engine.State.ToString(),
                sampleCount,
                availabilityPercent = Math.Round(availability, 1),
                avgLatencyMs = Math.Round(avgLatency, 1),
                stabilityScore = Math.Round(stability, 0)
            },
            about = new
            {
                version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0",
                runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                publicIp = _publicIp
            },
            events,
            series
        });
    }

    private static double[][] Series(TimeSeriesBuffer buffer)
    {
        var snap = buffer.SnapshotArray();
        var result = new double[snap.Length][];
        for (var i = 0; i < snap.Length; i++)
            result[i] = [snap[i].Time.ToUnixTimeSeconds(), Math.Round(snap[i].Value, 2)];
        return result;
    }

    private void RefreshPublicIpIfStale()
    {
        if (DateTimeOffset.UtcNow - _publicIpChecked < TimeSpan.FromMinutes(10)) return;
        _publicIpChecked = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                // GetPublicIpAsync lives on the concrete inventory service
                // (not on INetworkInventoryService), which is why the Worker
                // injects the concrete type — same as the GUI adapter does.
                var result = await _inventorySvc.GetPublicIpAsync();
                if (result.PublicIp is not null) _publicIp = result.PublicIp;
            }
            catch (Exception) { /* public IP is cosmetic for the dashboard */ }
        });
    }

    /// <summary>Quick tools for POST /api/tools/run: the same probe services
    /// and result trimming as the GUI adapter.</summary>
    private async Task<(bool Ok, string? Error, object? Result)> RunDashboardProbeAsync(
        DashboardProbeRequest request, CancellationToken ct)
    {
        try
        {
            switch (request.Tool)
            {
                case "ping":
                {
                    var ping = await _ping.PingOnceAsync(request.Target, 2000, ct);
                    var stats = ping.Statistics;
                    return (true, null, (object)new
                    {
                        tool = "ping",
                        target = request.Target,
                        sent = stats.Sent,
                        received = stats.Received,
                        lossPercent = Math.Round(stats.PacketLossPercent, 1),
                        averageMs = stats.AverageMs is { } avg ? Math.Round(avg, 1) : (double?)null,
                        reachable = stats.Received > 0
                    });
                }
                case "dns":
                {
                    var answer = await _dns.QueryAsync(request.Target, "A", null, 3000, ct);
                    return (true, null, (object)new
                    {
                        tool = "dns",
                        target = request.Target,
                        success = answer.Success,
                        elapsedMs = Math.Round(answer.ElapsedMs, 1),
                        answers = answer.Answers,
                        error = answer.Error
                    });
                }
                case "http":
                {
                    var url = request.Target.Contains("://", StringComparison.Ordinal)
                        ? request.Target
                        : "https://" + request.Target;
                    var probe = await _http.ProbeAsync(url, 5000, ct);
                    return (true, null, (object)new
                    {
                        tool = "http",
                        target = url,
                        success = probe.Success,
                        statusCode = probe.StatusCode,
                        totalMs = Math.Round(probe.TotalMs, 1),
                        dnsMs = Math.Round(probe.DnsMs, 1),
                        tcpMs = Math.Round(probe.TcpMs, 1),
                        tlsMs = Math.Round(probe.TlsMs, 1),
                        ttfbMs = Math.Round(probe.TtfbMs, 1),
                        error = probe.Error
                    });
                }
                default:
                    return (false, $"Unknown tool '{request.Tool}'. Use ping, dns or http.", null);
            }
        }
        catch (OperationCanceledException)
        {
            return (false, "The probe timed out.", null);
        }
        catch (Exception ex)
        {
            LogFailure(DiagnosticsCategories.Dashboard, "Dashboard quick tool", ex);
            return (false, "The probe failed.", null);
        }
    }

    private sealed record DashboardEventDto(long Time, string Severity, string Category, string Message);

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
