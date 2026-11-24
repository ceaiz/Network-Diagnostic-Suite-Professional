using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Logging;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Infrastructure.Plugins;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI;

#pragma warning disable CA1001 // v2.4.0 (Phase 0): the WPF Application object is owned by the
// framework and cannot be disposed by a container; _singleInstanceMutex and
// _activateSignal are disposed in OnExit.
public partial class App : Application
{
    private ServiceProvider? _services;
    private bool _exitStarted;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateSignal;

    /// <summary>True once a real exit has begun (used by MainWindow to skip hide-to-tray).</summary>
    public bool ExitStarted => _exitStarted;

    public static T GetService<T>() where T : class =>
        ((App)Current)._services!.GetService<T>()
        ?? throw new InvalidOperationException($"Service {typeof(T).Name} is not registered.");

    // v2.3.0 (Task 1): startup milestone timeline, created on first use so its
    // stopwatch starts as close to process start as this code can observe.
    private StartupTimeline? _timeline;
    private StartupTimeline Timeline => _timeline ??= new StartupTimeline(
        _services?.GetService<AppDiagnosticsLog>(), _services?.GetService<ILogger<App>>());

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _ = Timeline; // start the milestone clock before any other startup work
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Headless invocations (v1.9.0: --scheduled-run / --cli) guard on their
        // own mutex and never show UI: a scheduled run must work while the app
        // is closed, and a CLI call must not pop the "already running" dialog
        // when the GUI happens to be open.
        var headless = HeadlessMode.IsHeadless(e.Args);
        if (headless)
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true,
                "Local\\NetworkDiagnosticSuiteProfessional.Headless", out var headlessNew);
            if (!headlessNew)
            {
                Shutdown(0);
                return;
            }
        }
        else
        {
            // Single-instance guard: a second instance signals the first one, shows a clear
            // message and exits. The first instance listens for the signal and comes to front.
            _singleInstanceMutex = new Mutex(initiallyOwned: true,
                "Local\\NetworkDiagnosticSuiteProfessional.SingleInstance", out var createdNew);
            if (!createdNew)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ActivateSignalName, out var signal))
                    {
                        signal.Set();
                        signal.Dispose();
                    }
                }
                catch (Exception) { /* signaling is best-effort */ }
                MessageBox.Show("Network Diagnostic Suite Professional is already running.",
                    "Already running", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }
            StartActivationListener();
        }

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkDiagnosticSuiteProfessional");
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new JsonFileLoggerProvider(Path.Combine(appData, "logs")));
        });
        services.AddSingleton<IDatabase>(sp => new Database(Path.Combine(appData, "data.db"),
            sp.GetRequiredService<ILogger<Database>>()));
        services.AddSingleton<ISessionStore, SessionRepository>();
        // Interface registrations forward to the single concrete singleton instance so that
        // every consumer (GUI and engine) shares exactly one repository per store.
        services.AddSingleton<MeasurementWriter>();
        services.AddSingleton<IMeasurementPersistence>(sp => sp.GetRequiredService<MeasurementWriter>());
        services.AddSingleton<EventRepository>();
        services.AddSingleton<IEventRecorder>(sp => sp.GetRequiredService<EventRepository>());
        // v2.2.0: factory registration so JsonSettingsService receives the
        // diagnostics log — that activates SecretProtection.OnError wiring, so
        // a DPAPI-unprotect failure (a secret silently becoming "") is visible
        // in the Diagnostics Log page instead of failing silently.
        services.AddSingleton<ISettingsService>(sp =>
            new JsonSettingsService(null, null, sp.GetRequiredService<AppDiagnosticsLog>()));
        // App diagnostics log (v2.2.0): the in-memory record of dashboard /
        // notification / telegram / multi-target / discovery / topology events
        // that used to fail silently; shown on the Diagnostics Log page.
        services.AddSingleton<AppDiagnosticsLog>();
        // Alert notifications (Telegram + SMTP email). The factory form is used so
        // no HttpClient registration is needed: the service creates its own client
        // and reads the current settings on every send.
        services.AddSingleton<INotificationService>(sp =>
            new NotificationService(sp.GetRequiredService<ISettingsService>(), null, null,
                sp.GetRequiredService<AppDiagnosticsLog>()));

        services.AddSingleton<IPingService, PingService>();
        services.AddSingleton<DnsCache>();
        services.AddSingleton<DnsService>();
        services.AddSingleton<IDnsService>(sp => sp.GetRequiredService<DnsService>());
        services.AddSingleton<ITracerouteService>(sp => new TracerouteService(sp.GetRequiredService<DnsService>()));
        services.AddSingleton<ITcpPortService, TcpPortService>();
        services.AddSingleton<IHttpProbeService, HttpProbeService>();
        services.AddSingleton<IBandwidthTestService, BandwidthTestService>();
        services.AddSingleton<IPathMtuService, PathMtuService>();
        services.AddSingleton<NetworkInventoryService>();
        services.AddSingleton<INetworkInventoryService>(sp => sp.GetRequiredService<NetworkInventoryService>());
        services.AddSingleton<LanDiscoveryService>(sp => new LanDiscoveryService(
            sp.GetRequiredService<INetworkInventoryService>(), sp.GetRequiredService<DnsService>()));
        services.AddSingleton<ILanDiscoveryService>(sp => sp.GetRequiredService<LanDiscoveryService>());
        // v2.0.0 backend services wired into the GUI.
        services.AddSingleton<MultiTargetMonitor>();
        services.AddSingleton<SpeedTestService>(sp => new SpeedTestService(
            Path.Combine(appData, "speedtest-history.json")));
        services.AddSingleton<SnmpMonitorService>();
        services.AddSingleton<PacketCaptureService>();
        services.AddSingleton<LiveCaptureService>();
        services.AddSingleton<HistoryTrendRepository>();
        services.AddSingleton<GeoIpService>();
        services.AddSingleton<WhoisService>();
        services.AddSingleton<WiFiSurveyService>();
        services.AddSingleton<WakeOnLanService>();
        services.AddSingleton<NtpService>();
        services.AddSingleton<UpdateService>();
        // Analytics gets its optional history-trend source via the GUI-side adapter
        // over the SQLite HistoryTrendRepository (v2.0.0).
        services.AddSingleton<IAnalyticsEngine>(sp => new AnalyticsEngine(
            new HistoryTrendAdapter(sp.GetRequiredService<HistoryTrendRepository>())));
        services.AddSingleton<IQualityScorer, QualityScorer>();
        services.AddSingleton<ITopologyService, TopologyService>();
        services.AddSingleton<DiagnosticOrchestrator>();
        services.AddSingleton<MonitoringEngine>();
        services.AddSingleton<ReportService>();

        services.AddSingleton<ThemeService>();
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<UiNotifier>();
        services.AddSingleton<IUiNotifier>(sp => sp.GetRequiredService<UiNotifier>());
        services.AddSingleton<WebDashboardService>();
        // Two-way Telegram /status commands (v2.1.0). The status text is built
        // lazily per command from the live view model + multi-target snapshots.
        services.AddSingleton<TelegramStatusService>(sp => new TelegramStatusService(
            sp.GetRequiredService<ISettingsService>(),
            () =>
            {
                var monitoring = sp.GetRequiredService<MonitoringViewModel>();
                var multi = sp.GetRequiredService<MultiTargetMonitor>();
                var snapshots = multi.Snapshots;
                var down = snapshots.Count(s => s.Status == TargetStatus.Down);
                var targets = snapshots.Count == 0
                    ? "Multi-target monitoring: no targets configured."
                    : $"Targets: {snapshots.Count - down}/{snapshots.Count} up, {down} down.";
                var latency = monitoring.SampleCount > 0
                    ? $"Average latency {monitoring.AvgLatency:F0} ms, availability {monitoring.AvailabilityPercent:F1}%."
                    : "No monitoring samples yet.";
                return $"Network status — monitoring: {monitoring.State}. {latency} {targets}";
            },
            http: null,
            targetsProvider: () =>
            {
                // /targets (v2.2.0): per-target lines from the live snapshots.
                var multi = sp.GetRequiredService<MultiTargetMonitor>();
                var snapshots = multi.Snapshots;
                if (multi.State == MonitoringState.Stopped || snapshots.Count == 0)
                    return "Multi-target monitor is not running.";
                return string.Join("\n", snapshots.Select(t =>
                    $"{t.Name} ({t.Host}): {t.Status}" +
                    (t.LastLatencyMs is { } ms ? $", {ms:F0} ms" : ", no sample yet")));
            },
            reportProvider: () =>
            {
                // /report (v2.2.0): the latest stored session summary when one
                // exists, else the live monitoring state.
                // v2.3.0 (Task 4): this provider runs on the Telegram polling
                // thread and used to block it with GetAwaiter().GetResult() on
                // a database read (sync-over-async). It now returns the most
                // recent asynchronously-refreshed summary (refreshed in the
                // background on every call) and falls back to the live
                // monitoring state until the first refresh lands.
                TelegramReportCache.RequestRefresh(sp);
                if (TelegramReportCache.Latest is { } cached)
                    return cached;
                var monitoring = sp.GetRequiredService<MonitoringViewModel>();
                return $"No stored sessions yet. Monitoring: {monitoring.State}, {monitoring.SampleCount} sample(s) this session.";
            },
            diagnostics: sp.GetRequiredService<AppDiagnosticsLog>()));
        services.AddSingleton<FloatingWidgetService>();
        services.AddSingleton<DeviceWatchService>();
        services.AddSingleton<ScheduledRunService>();
        services.AddSingleton<CliRunner>();
        services.AddSingleton<TaskSchedulerService>();
        services.AddSingleton<WeeklyReportService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<MonitoringViewModel>();
        services.AddSingleton<TopologyViewModel>();
        services.AddSingleton<ToolsViewModel>();
        services.AddSingleton<AnalyticsViewModel>();
        services.AddSingleton<TimelineViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<ReportsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<AppDiagnosticsViewModel>();
        services.AddSingleton<TrafficInspectorViewModel>();
        services.AddSingleton<MainWindow>();

        _services = services.BuildServiceProvider();
        Timeline.Mark("service provider built");

        // ── v2.3.0 (Task 1) cold-start restructure ─────────────────────────
        // Before: OnStartup awaited database initialization (connection open,
        // WAL pragma, version check, full migration chain) and then
        // synchronously constructed/resolved every post-window service BEFORE
        // the main window was shown, so all of it delayed first paint.
        // Now: initialization is DISPATCHED to a thread-pool thread here
        // (StartInitialization returns immediately), the window is created and
        // shown with only the truly-needed synchronous minimum (theme +
        // language, which must be right at first paint), and everything
        // data-dependent or non-essential runs afterwards in
        // CompleteGuiStartupAsync, which first awaits the database ready-task.
        var database = _services.GetRequiredService<IDatabase>();
        var dbReady = database.StartInitialization();

        // Headless entry points (v1.9.0): run without a window and exit with a
        // status code — 0 when the scheduled run / CLI command succeeded.
        // Headless behaviour is unchanged: it still awaits initialization and
        // recovery before running, it just no longer pays for a window.
        if (headless)
        {
            try { await dbReady; }
            catch (Exception ex)
            {
                MessageBox.Show($"Database initialization failed:\n{ex.Message}", "Startup error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }
            Timeline.Mark("database ready (headless)");

            // ── v2.3.0 (Task 2a) startup recovery ──────────────────────────
            // Close any session a previous crash/kill left open (EndedAt IS NULL):
            // it is ended at its last sample/event, scored, and marked "[Recovered]"
            // in its notes. Best-effort — a failure must never block startup, and
            // the sessions simply stay open for the next launch's attempt.
            // Ordering contract (preserved): recovery runs AFTER the database
            // is initialized — here, after awaiting the ready-task.
            try { await _services.GetRequiredService<ISessionStore>().CloseOpenSessionsAsync(markRecovered: true); }
            catch (Exception ex)
            {
                // v2.3.0 (Task 4): recovery failures are recorded, not swallowed.
                try { _services.GetRequiredService<AppDiagnosticsLog>().Add(DiagnosticsCategories.Service, "Startup session recovery failed: " + ex.Message); } catch (Exception) { }
            }
            // ── end v2.3.0 (Task 2a) startup recovery ──────────────────────

            var exitCode = 0;
            try
            {
                if (HeadlessMode.IsScheduledRun(e.Args))
                    await _services.GetRequiredService<ScheduledRunService>().RunOnceAsync(CancellationToken.None);
                else if (HeadlessMode.ParseCli(e.Args) is { } cli)
                    exitCode = await _services.GetRequiredService<CliRunner>().RunAsync(cli.Command, cli.Target);
            }
            catch (Exception ex)
            {
                // v2.5 audit: the headless run's failure still exits 1, but
                // the reason is recorded instead of swallowed.
                try { _services.GetRequiredService<AppDiagnosticsLog>().Add(DiagnosticsCategories.Service, "Headless run failed: " + ex.Message); } catch (Exception) { }
                exitCode = 1;
            }
            Shutdown(exitCode);
            return;
        }

        var theme = _services.GetRequiredService<ThemeService>();
        theme.ApplyFromSettings();
        _services.GetRequiredService<LocalizationService>().ApplyFromSettings();

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        Timeline.Mark("main window shown");

        // Everything else happens after first paint, in the background.
        _ = CompleteGuiStartupAsync(dbReady);
    }

    /// <summary>
    /// v2.3.0 (Task 1): the deferred half of GUI startup. Awaits database
    /// readiness (initialization itself runs on a thread-pool thread), runs
    /// the Task-2a session recovery, wires the tray and alert subscriptions,
    /// then starts the non-essential services in their original relative
    /// order through the fault-isolating <see cref="DeferredStartupScheduler"/>.
    /// Every failure is recorded in the Diagnostics Log instead of being
    /// swallowed or blocking the window.
    /// </summary>
    private async Task CompleteGuiStartupAsync(Task dbReady)
    {
        var services = _services!;
        try { await dbReady.ConfigureAwait(true); }
        catch (Exception ex)
        {
            try { services.GetRequiredService<AppDiagnosticsLog>().Add(DiagnosticsCategories.Service, "Database initialization failed: " + ex.Message); } catch (Exception) { }
            MessageBox.Show($"Database initialization failed:\n{ex.Message}", "Startup error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        Timeline.Mark("database ready");

        // ── v2.3.0 (Task 2a) startup recovery ──────────────────────────────
        // Close any session a previous crash/kill left open (EndedAt IS NULL):
        // it is ended at its last sample/event, scored, and marked "[Recovered]"
        // in its notes. Best-effort — a failure must never block startup, and
        // the sessions simply stay open for the next launch's attempt.
        // Ordering contract (preserved): recovery runs AFTER the database is
        // initialized — here, after awaiting the ready-task above.
        try { await services.GetRequiredService<ISessionStore>().CloseOpenSessionsAsync(markRecovered: true); }
        catch (Exception ex)
        {
            // v2.3.0 (Task 4): recovery failures are recorded, not swallowed.
            try { services.GetRequiredService<AppDiagnosticsLog>().Add(DiagnosticsCategories.Service, "Startup session recovery failed: " + ex.Message); } catch (Exception) { }
        }
        // ── end v2.3.0 (Task 2a) startup recovery ──────────────────────────
        Timeline.Mark("startup session recovery complete");

        // Tray icon is created only after the window exists so the shell has both surfaces.
        var tray = services.GetRequiredService<TrayService>();
        tray.ShowRequested += () => _ = Dispatcher.InvokeAsync(ShowMainWindow);
        tray.ExitRequested += () => _ = Dispatcher.InvokeAsync(RequestFullExit);

        // Alert notifications: subscribe once, for the life of the app (both sides
        // are singletons, so no unsubscribe is needed). The engine already
        // fault-isolates its subscribers, and NotificationService.Notify never
        // throws — a failing Telegram/SMTP send cannot disturb the monitoring loop.
        var notifications = services.GetRequiredService<INotificationService>();
        var settingsService = services.GetRequiredService<ISettingsService>();
        services.GetRequiredService<MonitoringEngine>().AlertRaised += (_, alert) =>
        {
            notifications.Notify(alert);
            // Optional alert sound (v1.9.0); read live so toggling the setting
            // takes effect without a restart.
            if (settingsService.Current.Notifications?.SoundOnAlert == true)
                System.Media.SystemSounds.Exclamation.Play();
        };

        // Multi-target alerts (v2.0.0) flow through the same notification + sound
        // plumbing as MonitoringEngine alerts. The monitor itself records the
        // events (it was built with IEventRecorder), so subscribers only notify.
        services.GetRequiredService<MultiTargetMonitor>().TargetAlertRaised += (_, alert) =>
        {
            notifications.Notify(alert);
            if (settingsService.Current.Notifications?.SoundOnAlert == true)
                System.Media.SystemSounds.Exclamation.Play();
        };

        // Deferred services, in the same relative order the old synchronous
        // OnStartup started them. The floating widget's event wiring stays
        // unconditional (Settings can show it later); only its Show is opt-in.
        var settings = settingsService.Current;
        var floatingWidget = services.GetRequiredService<FloatingWidgetService>();
        floatingWidget.ShowMainWindowRequested += (_, _) => _ = Dispatcher.InvokeAsync(ShowMainWindow);

        var deferred = new DeferredStartupScheduler(
            services.GetService<AppDiagnosticsLog>(), services.GetService<ILogger<App>>());
        if (settings.DashboardEnabled)
            deferred.EnqueueAsync("web dashboard autostart",
                () => services.GetRequiredService<WebDashboardService>().StartAsync());

        // Two-way Telegram /status (v2.1.0): opt-in; the service itself also
        // no-ops until Telegram notifications are configured.
        if (settings.TelegramStatusCommandsEnabled)
            deferred.Enqueue("telegram status commands",
                () => services.GetRequiredService<TelegramStatusService>().Start());

        // Floating mini widget (v2.1.0): opt-in at startup; Settings toggles it live.
        if (settings.FloatingWidgetEnabled)
            deferred.Enqueue("floating widget", () => floatingWidget.Show());

        // Scheduled diagnostics: started unconditionally — the service checks
        // the opt-in schedule every 30 s and no-ops while it is disabled.
        deferred.Enqueue("scheduled diagnostics",
            () => services.GetRequiredService<ScheduledRunService>().Start());

        // Device watch (v2.2.0): also unconditional — its loop polls only while
        // DeviceWatchEnabled is on, re-reading the setting every cycle.
        deferred.Enqueue("device watch",
            () => services.GetRequiredService<DeviceWatchService>().Start());

        // Weekly uptime report email: also unconditional — the service checks
        // its own opt-in setting every minute and no-ops while disabled.
        deferred.Enqueue("weekly report",
            () => services.GetRequiredService<WeeklyReportService>().Start());

        // Automatic history retention (v1.9.0): purge sessions older than the
        // configured window once at startup; 0 keeps everything. Best-effort —
        // a failing purge must never block startup (the queue logs it).
        if (settings.HistoryRetentionDays > 0)
        {
            var store = services.GetRequiredService<ISessionStore>();
            var retentionDays = settings.HistoryRetentionDays;
            deferred.EnqueueAsync("history retention purge",
                () => store.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-retentionDays)));
        }

        if (settings.CheckUpdatesOnStart)
            deferred.Enqueue("update check", () => { _ = CheckForUpdatesAsync(delaySeconds: 15); });

        await deferred.RunAllAsync().ConfigureAwait(true);
        Timeline.Mark("deferred services started");
    }

    private async Task CheckForUpdatesAsync(int delaySeconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
        try
        {
            var updater = _services?.GetService<UpdateService>();
            if (updater is null) return;
            var result = await updater.CheckAsync();
            if (result.HasUpdate)
            {
                GetService<IUiNotifier>().ShowToast(
                    $"Update available: {result.LatestTag}\n{result.ReleaseUrl}", "Informational");
            }
        }
        catch (Exception ex)
        {
            // Update checks must never interfere with the running app — but
            // the failure is recorded (v2.5 audit: no fully silent catches).
            _services?.GetService<AppDiagnosticsLog>()?.Add(DiagnosticsCategories.Notifications,
                $"Update check failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void ShowMainWindow()
    {
        var window = MainWindow ?? _services?.GetService<MainWindow>();
        if (window is null) return;
        window.Show();
        window.WindowState = window.WindowState == WindowState.Minimized ? WindowState.Normal : window.WindowState;
        window.Activate();
    }

    /// <summary>
    /// Real exit: disposes the tray icon first (no ghost tray/taskbar icons), then stops the
    /// web dashboard and the monitoring engine asynchronously with an overall timeout, and
    /// finally shuts the application down. Nothing blocks the UI thread on a service task.
    /// </summary>
    public void RequestFullExit()
    {
        if (_exitStarted) return;
        _exitStarted = true;
        _ = ExitCleanupAsync();
    }

    private async Task ExitCleanupAsync()
    {
        try
        {
            var logger = _services?.GetService<ILogger<App>>();
            logger?.LogInformation("Application exit requested — disposing tray, dashboard and services");

            (_services?.GetService<MainWindow>())?.PrepareRealExit();
            _services?.GetService<TrayService>()?.Dispose();
            var telegramStatus = _services?.GetService<TelegramStatusService>();
            if (telegramStatus is not null) await telegramStatus.StopAsync();
            _services?.GetService<FloatingWidgetService>()?.Hide();
            var cleanup = Task.WhenAll(StopDashboardSafeAsync(logger), StopMonitorSafeAsync(logger), StopSchedulerSafeAsync(logger), StopDeviceWatchSafeAsync(logger));
            try
            {
                await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                // v2.5 audit fix: the old code re-awaited the cleanup task
                // here, which could hang the shutdown forever if a stop call
                // never completed. Log, observe late faults asynchronously,
                // and proceed to Shutdown regardless.
                logger?.LogWarning("Exit cleanup timed out after 5 s — continuing shutdown.");
                _ = cleanup.ContinueWith(static t => _ = t.Exception,
                    TaskContinuationOptions.OnlyOnFaulted);
            }
            // ── v2.3.0 (Task 2a) exit close ────────────────────────────────
            // StopMonitorSafeAsync above stops the engine, which now closes its
            // own session. This safety net closes any OTHER session still open
            // at exit (e.g. one created whose engine start failed), scored and
            // ended at its last sample/event — without the "[Recovered]" marker,
            // since this is a normal exit, not a crash recovery.
            try
            {
                var store = _services?.GetService<ISessionStore>();
                if (store is not null) await store.CloseOpenSessionsAsync(markRecovered: false);
            }
            catch (Exception ex) { logger?.LogWarning(ex, "Exit session close failed"); }
            // ── end v2.3.0 (Task 2a) exit close ────────────────────────────
        }
        catch (Exception)
        {
            // Shutdown must never hang on a failing background service.
        }
        Shutdown(0);
    }

    private async Task StopDashboardSafeAsync(ILogger<App>? logger)
    {
        try
        {
            var dashboard = _services?.GetService<WebDashboardService>();
            if (dashboard is { IsRunning: true }) await dashboard.StopAsync();
        }
        catch (Exception ex) { logger?.LogWarning(ex, "Dashboard stop failed during exit"); }
    }

    private async Task StopSchedulerSafeAsync(ILogger<App>? logger)
    {
        try
        {
            var scheduler = _services?.GetService<ScheduledRunService>();
            if (scheduler is { IsRunning: true }) await scheduler.StopAsync();
        }
        catch (Exception ex) { logger?.LogWarning(ex, "Scheduler stop failed during exit"); }
    }

    private async Task StopDeviceWatchSafeAsync(ILogger<App>? logger)
    {
        try
        {
            var watch = _services?.GetService<DeviceWatchService>();
            if (watch is { IsRunning: true }) await watch.StopAsync();
        }
        catch (Exception ex) { logger?.LogWarning(ex, "Device watch stop failed during exit"); }
    }

    private async Task StopMonitorSafeAsync(ILogger<App>? logger)
    {
        try
        {
            var monitor = _services?.GetService<MonitoringEngine>();
            if (monitor is not null && monitor.State != MonitoringState.Stopped) await monitor.StopAsync();
        }
        catch (Exception ex) { logger?.LogWarning(ex, "Monitoring stop failed during exit"); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // RequestFullExit performs the async cleanup BEFORE calling Shutdown(), so by the time
        // OnExit runs there is nothing left to stop. Any other path (e.g. a failed startup)
        // never started the dashboard/monitor. The activation listener dies with the process.
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _activateSignal?.Dispose();
        _services?.Dispose();
        base.OnExit(e);
    }

    private const string ActivateSignalName = "Local\\NetworkDiagnosticSuiteProfessional.Activate";

    private void StartActivationListener()
    {
        try
        {
            _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateSignalName, out _);
            var dispatcher = Dispatcher;
            Task.Run(async () =>
            {
                while (_activateSignal.WaitOne())
                {
                    _ = dispatcher.InvokeAsync(ShowMainWindow);
                }
            });
        }
        catch (Exception) { /* activation forwarding is best-effort */ }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { _services?.GetService<ILogger<App>>()?.LogError(e.Exception, "Unhandled UI exception"); } catch { }
        MessageBox.Show($"An unexpected error occurred and was logged:\n\n{e.Exception.Message}",
            "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        try { _services?.GetService<ILogger<App>>()?.LogError(e.Exception, "Unobserved task exception"); } catch { }
        e.SetObserved();
    }
}


/// <summary>
/// v2.3.0 (Task 4): asynchronously-refreshed cache behind the Telegram
/// /report provider, replacing its previous sync-over-async database read
/// (GetAwaiter().GetResult() on the polling thread). Refreshes are
/// single-flight and fault-swallowing: a failed refresh simply keeps the
/// previous summary.
/// </summary>
internal static class TelegramReportCache
{
    private static int _refreshing;
    public static string? Latest { get; private set; }

    public static void RequestRefresh(IServiceProvider services)
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var sessions = await services.GetRequiredService<ISessionStore>()
                    .ListSessionsAsync(new SessionFilter(null, null, null, null, 1))
                    .ConfigureAwait(false);
                if (sessions.Count > 0)
                {
                    var last = sessions[0];
                    Latest = $"Latest session: {last.Name} ({last.Type}), started {last.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm}, " +
                           $"{last.SampleCount} sample(s)" +
                           (last.QualityScore is { } q ? $", quality {q}/100" : "") +
                           (last.AvgLatencyMs is { } avg ? $", avg latency {avg:F0} ms" : "") + ".";
                }
            }
            catch (Exception) { /* keep the previous summary; /report falls back to live state */ }
            finally { Interlocked.Exchange(ref _refreshing, 0); }
        });
    }
}
