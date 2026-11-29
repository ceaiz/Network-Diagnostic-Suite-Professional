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
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Reporting;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI;

#pragma warning disable CA1001 // v2.4.0 (Phase 0): the WPF Application object is owned by the
// framework and cannot be disposed by a container; _singleInstanceMutex and
// _activateSignal are disposed in OnExit.
public partial class App : Application
{
    private ServiceProvider? _services;
    private bool _exitStarted;
    private Mutex? _singleInstanceMutex;
    /// <summary>v2.9.0 (Part C, finding 14): whether THIS instance owns
    /// the single-instance mutex. The non-owning second instance used to
    /// call ReleaseMutex in OnExit anyway, which throws
    /// ApplicationException for a non-owner.</summary>
    private bool _ownsSingleInstanceMutex;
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
            _singleInstanceMutex = CreateOwnedMutex(
                "Local\\NetworkDiagnosticSuiteProfessional.Headless", out var headlessNew);
            _ownsSingleInstanceMutex = headlessNew;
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
            _singleInstanceMutex = CreateOwnedMutex(
                "Local\\NetworkDiagnosticSuiteProfessional.SingleInstance", out var createdNew);
            _ownsSingleInstanceMutex = createdNew;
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
        // v2.7.1: the composition root lives in AppServices so the DI
        // composition test builds the container through the same code path.
        _services = AppServices.BuildServiceProvider(appData);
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
        // v2.6.0 (item 10): one explicit process-start -> main-window-ready
        // total per launch in the Diagnostics Log (StartupTimeline.Mark also
        // records each milestone; this is the headline number).
        try
        {
            _services.GetRequiredService<AppDiagnosticsLog>().Add(DiagnosticsCategories.Service,
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"Startup: main window ready in {StartupTimeline.ElapsedSinceProcessStart.TotalMilliseconds:F0} ms from process start."));
        }
        catch (Exception) { /* diagnostics must never break startup */ }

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
    /// <summary>
    /// v2.7.1 startup self-check: resolves the capture service and the two
    /// section view-models whose silent failure defined the v2.7.0
    /// regressions, and records each result in the
    /// <see cref="SectionHealthRegistry"/>. A failed probe is written to
    /// the Diagnostics Log with the exception — the failure is visible on
    /// the System Status page instead of surfacing as a blank section.
    /// </summary>
    private static void RunStartupSelfCheck(IServiceProvider services)
    {
        var health = services.GetRequiredService<SectionHealthRegistry>();
        var log = services.GetService<AppDiagnosticsLog>();

        string Probe<T>(string label) where T : class
        {
            try
            {
                _ = services.GetRequiredService<T>();
                return SectionHealthRegistry.Ok;
            }
            catch (Exception ex)
            {
                try { log?.Add(DiagnosticsCategories.Service, $"Startup self-check failed for {label}: {ex.GetType().Name}: {ex.Message}"); }
                catch (Exception) { /* logging must never break startup */ }
                return $"Failed: {ex.GetType().Name}: {ex.Message}";
            }
        }

        health.RecordSelfCheck(
            Probe<LiveCaptureService>("capture service"),
            Probe<ToolsViewModel>("Tools"),
            Probe<TrafficInspectorViewModel>("Traffic Inspector"));
    }

    private async Task CompleteGuiStartupAsync(Task dbReady)
    {
        var services = _services!;
        // v2.8.0 (item 7): chart-construction failures route through the
        // Part A error path (Diagnostics Log, "Charts" category) instead of
        // escaping to the DispatcherUnhandledException "Unexpected error"
        // popup. Wired once here; ChartPanelView keeps the sink static
        // because pages construct chart panels in XAML, outside DI.
        ChartPanelView.DiagnosticsSink = message =>
        {
            try { services.GetService<AppDiagnosticsLog>()?.Add(DiagnosticsCategories.Charts, message); }
            catch (Exception) { /* diagnostics must never break a chart */ }
        };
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

        // ── v2.7.1 startup self-check ─────────────────────────────────────
        // The v2.7.0 regressions (dead Inspector, dead Tools) failed with
        // no error and no log entry. From 2.7.1 the app verifies its own
        // composition at startup: the capture service must be
        // constructible and the Tools / Inspector view-models resolvable.
        // Results land in the SectionHealthRegistry (System Status page +
        // diagnostics bundle) and any failure is written to the
        // Diagnostics Log — visible, never silent.
        RunStartupSelfCheck(services);
        Timeline.Mark("startup self-check complete");

        // Tray icon is created only after the window exists so the shell has both surfaces.
        var tray = services.GetRequiredService<TrayService>();
        tray.ShowRequested += () => _ = Dispatcher.InvokeAsync(ShowMainWindow);
        tray.ExitRequested += () => _ = Dispatcher.InvokeAsync(RequestFullExit);

        // Alert notifications: subscribe once, for the life of the app (both sides
        // are singletons, so no unsubscribe is needed). The engine already
        // fault-isolates its subscribers, and NotificationService.Notify never
        // throws — a failing notification attempt cannot disturb the monitoring loop.
        var notifications = services.GetRequiredService<INotificationService>();
        var settingsService = services.GetRequiredService<ISettingsService>();
        // Desktop notifications + sound (v2.6.0, Phase 3 item 5): one service
        // owns both local surfaces; its pure gate limits them to important
        // (Warning/Critical) alerts and reads the settings live, so toggling
        // takes effect without a restart. The tray created above is its
        // balloon surface.
        var desktopNotifications = services.GetRequiredService<DesktopNotificationService>();
        desktopNotifications.AttachTray(tray);
        services.GetRequiredService<MonitoringEngine>().AlertRaised += (_, alert) =>
        {
            notifications.Notify(alert);
            desktopNotifications.NotifyImportant(alert);
        };

        // Multi-target alerts (v2.0.0) flow through the same notification + sound
        // plumbing as MonitoringEngine alerts. The monitor itself records the
        // events (it was built with IEventRecorder), so subscribers only notify.
        services.GetRequiredService<MultiTargetMonitor>().TargetAlertRaised += (_, alert) =>
        {
            notifications.Notify(alert);
            desktopNotifications.NotifyImportant(alert);
        };

        // Anomaly alerts (v2.6.0, Phase 2): the engines ALREADY record every
        // anomaly as a network_event; this subscription is the notification
        // half of the same established alert flow — the record is converted
        // with AnomalyEventFactory (the same conversion the engines record)
        // and pushed through the NotificationService plus the local
        // desktop/sound service, exactly like a target-down alert. Only
        // OPENED/escalated records notify; a recovery closes the anomaly in
        // the Live Monitoring list and in history, without a second alert.
        void OnAnomalyForNotifications(object? sender, AnomalyRecord record)
        {
            if (!record.IsActive) return;
            var alert = AnomalyEventFactory.ToNetworkEvent(record);
            notifications.Notify(alert);
            desktopNotifications.NotifyImportant(alert);
        }
        services.GetRequiredService<MonitoringEngine>().AnomalyRaised += OnAnomalyForNotifications;
        services.GetRequiredService<MultiTargetMonitor>().AnomalyRaised += OnAnomalyForNotifications;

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

        // Weekly uptime report: also unconditional — the service checks
        // its own opt-in setting every minute and no-ops while disabled.
        deferred.Enqueue("weekly report",
            () => services.GetRequiredService<WeeklyReportService>().Start());

        // Automatic history retention (v1.9.0): purge sessions older than the
        // configured window once at startup; 0 keeps everything. Best-effort —
        // a failing purge must never block startup (the queue logs it).
        // v2.7.0 (§2.8): the pass now also purges network events/anomalies
        // (they previously survived as orphans), both through the
        // bounded-batch repository methods, and the RetentionService below
        // re-runs the same pass every few hours while the app runs.
        if (HistoryRetention.ComputeCutoff(settings.HistoryRetentionDays, DateTimeOffset.UtcNow) is { } startupCutoff)
        {
            var store = services.GetRequiredService<ISessionStore>();
            var events = services.GetRequiredService<EventRepository>();
            var targetSamples = services.GetRequiredService<MultiTargetSampleRepository>();
            deferred.EnqueueAsync("history retention purge", async () =>
            {
                await store.PurgeOlderThanAsync(startupCutoff);
                await events.DeleteOlderThanAsync(startupCutoff);
                // v2.9.0 (Part C, finding 2): multi-target samples purge
                // with the same cutoff — the table previously grew
                // without bound.
                await targetSamples.DeleteOlderThanAsync(startupCutoff);
            });
        }

        // Periodic history retention (v2.7.0, §2.8): unconditional start —
        // each pass re-reads HistoryRetentionDays and no-ops at 0.
        deferred.Enqueue("history retention service",
            () => services.GetRequiredService<RetentionService>().Start());

        // Weekly smart summary (v2.9.0, Part B item 9): generates into
        // Exports/Reports when the last one is older than a week; the
        // service itself decides and no-ops when fresh.
        deferred.Enqueue("weekly smart summary",
            () => _ = GenerateWeeklySummarySafelyAsync(services));

        if (settings.CheckUpdatesOnStart)
            deferred.Enqueue("update check", () => { _ = CheckForUpdatesAsync(delaySeconds: 15); });

        await deferred.RunAllAsync().ConfigureAwait(true);
        Timeline.Mark("deferred services started");
    }

    /// <summary>Background weekly-summary generation: failures are
    /// logged to Diagnostics and never surface as UI errors (the manual
    /// Reports-section button reports its own failures).</summary>
    private static async Task GenerateWeeklySummarySafelyAsync(IServiceProvider services)
    {
        try
        {
            var path = await services.GetRequiredService<SmartSummaryService>().GenerateIfDueAsync();
            if (path is not null)
                services.GetService<NetworkDiagnostic.Core.Services.AppDiagnosticsLog>()?.Add(
                    "SmartSummary", $"Weekly smart summary generated: {path}");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            services.GetService<NetworkDiagnostic.Core.Services.AppDiagnosticsLog>()?.Add(
                "SmartSummary", $"Weekly smart summary generation failed: {ex.Message}");
        }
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
            _services?.GetService<FloatingWidgetService>()?.Hide();
            var cleanup = Task.WhenAll(StopDashboardSafeAsync(logger), StopMonitorSafeAsync(logger), StopMultiTargetSafeAsync(logger), StopSchedulerSafeAsync(logger), StopDeviceWatchSafeAsync(logger), StopRetentionSafeAsync(logger));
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

    private async Task StopRetentionSafeAsync(ILogger<App>? logger)
    {
        try
        {
            var retention = _services?.GetService<RetentionService>();
            if (retention is { IsRunning: true }) await retention.StopAsync();
        }
        catch (Exception ex) { logger?.LogWarning(ex, "Retention service stop failed during exit"); }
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

    /// <summary>v2.9.0 (Part C, finding 23): the multi-target monitor was
    /// missing from exit cleanup — its loop kept probing, recording
    /// events and writing samples while sessions were closed and the DI
    /// container was disposed.</summary>
    private async Task StopMultiTargetSafeAsync(ILogger<App>? logger)
    {
        try
        {
            var multi = _services?.GetService<MultiTargetMonitor>();
            if (multi is not null && multi.State != MonitoringState.Stopped) await multi.StopAsync();
        }
        catch (Exception ex) { logger?.LogWarning(ex, "Multi-target stop failed during exit"); }
    }

    /// <summary>Creates a named mutex treating an ABANDONED mutex (the
    /// previous instance was killed) as acquired (v2.9.0, finding 14):
    /// the constructor throws AbandonedMutexException in that case even
    /// though ownership HAS passed to this instance — unhandled, it
    /// crashed the async void OnStartup.</summary>
    private static Mutex CreateOwnedMutex(string name, out bool createdNew)
    {
        try
        {
            return new Mutex(initiallyOwned: true, name, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            // Ownership passed to us with the exception; the handle from
            // the throwing constructor is unavailable, so reopen the
            // mutex by name and claim it without blocking: if another
            // instance somehow claimed it first, we are the second
            // instance and the caller takes the not-owned path.
            var mutex = new Mutex(false, name);
            try { createdNew = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { createdNew = true; } // WaitOne grants ownership as it throws
            return mutex;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // RequestFullExit performs the async cleanup BEFORE calling Shutdown(), so by the time
        // OnExit runs there is nothing left to stop. Any other path (e.g. a failed startup)
        // never started the dashboard/monitor. The activation listener dies with the process.
        // Finding 14: only the OWNING instance may release the mutex.
        if (_ownsSingleInstanceMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); }
            catch (ApplicationException) { /* not owned on this thread — nothing to release */ }
        }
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
