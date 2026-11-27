using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Logging;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// The application's composition root (v2.7.1): the ONE place where the
/// service collection is built. Extracted from App.OnStartup so the DI
/// composition test builds the container through exactly the same code
/// path as the running app — the two cannot drift apart. A registration
/// missing here is missing in the app, and the composition test fails.
/// </summary>
public static class AppServices
{
    /// <summary>Builds the service provider exactly as the app does at startup.</summary>
    public static ServiceProvider BuildServiceProvider(string appData) =>
        CreateServices(appData).BuildServiceProvider();

    /// <summary>
    /// The registrations themselves, exposed so the DI composition test
    /// enumerates and resolves EVERY registered service through the same
    /// code path the app uses.
    /// </summary>
    public static ServiceCollection CreateServices(string appData)
    {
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
        // v2.8.0 (item 6 follow-through): per-target latency sample store —
        // MultiTargetMonitor picks it up through its optional constructor
        // parameter, the view model and the web dashboard read it back.
        services.AddSingleton<MultiTargetSampleRepository>();
        services.AddSingleton<IMultiTargetSampleStore>(sp => sp.GetRequiredService<MultiTargetSampleRepository>());
        // v2.2.0: factory registration so JsonSettingsService receives the
        // diagnostics log — that activates SecretProtection.OnError wiring, so
        // a DPAPI-unprotect failure (a secret silently becoming "") is visible
        // in the Diagnostics Log page instead of failing silently.
        services.AddSingleton<ISettingsService>(sp =>
            new JsonSettingsService(null, null, sp.GetRequiredService<AppDiagnosticsLog>()));
        // App diagnostics log (v2.2.0): the in-memory record of dashboard /
        // notification / multi-target / discovery events
        // that used to fail silently; shown on the Diagnostics Log page.
        services.AddSingleton<AppDiagnosticsLog>();
        // v2.7.1: section health registry + diagnostics bundle (hotfix
        // Phase 0/2): startup self-check results and section failures are
        // recorded here, shown on the System Status page, and copyable as
        // one bundle — a section must never fail silently again.
        services.AddSingleton<SectionHealthRegistry>();
        services.AddSingleton<DiagnosticsBundleService>();
        // Alert notification dispatch + attempt recording (v2.8.0: no
        // outbound channel remains; the service records attempts and reads
        // the current settings on every send).
        services.AddSingleton<INotificationService>(sp =>
            new NotificationService(sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<AppDiagnosticsLog>()));
        // v2.6.0 (Phase 2/3 GUI wiring): smart-brain composition. The baseline
        // provider is a caching wrapper over the Infrastructure repository;
        // constructing it touches no database (learning is lazy and a failed
        // refresh keeps the last snapshot / returns null), so the engines stay
        // fully functional — just anomaly-silent — if the DB is unavailable.
        // MonitoringEngine and MultiTargetMonitor pick the detector + provider
        // up through their optional constructor parameters.
        services.AddSingleton<IBaselineSource>(sp => new BaselineRepository(
            sp.GetRequiredService<IDatabase>()));
        services.AddSingleton<IBaselineProvider>(sp => new CachedBaselineProvider(
            sp.GetRequiredService<IBaselineSource>()));
        services.AddSingleton<AnomalyDetector>();
        // History Q&A (Phase 2): template service over the Infrastructure
        // history-query repository; HistoryViewModel injects it. The
        // source is registered in its own right: SmartSummaryService
        // (v2.9.0) consumes IHistoryQuerySource directly — the 2.9.0 CI
        // composition tests caught it resolving the repository only
        // inside this factory, which left the interface unresolvable.
        services.AddSingleton<IHistoryQuerySource>(sp => new HistoryQueryRepository(
            sp.GetRequiredService<IDatabase>()));
        services.AddSingleton<HistoryQuestionService>(sp => new HistoryQuestionService(
            sp.GetRequiredService<IHistoryQuerySource>()));
        // Desktop notifications + alert sound (Phase 3 item 5): GUI-only —
        // the tray is attached in CompleteGuiStartupAsync once it exists.
        services.AddSingleton<DesktopNotificationService>();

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
        services.AddSingleton<DiagnosticOrchestrator>();
        services.AddSingleton<MonitoringEngine>();
        services.AddSingleton<ReportService>();

        services.AddSingleton<ThemeService>();
        services.AddSingleton<NetworkHealthService>();
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<UiNotifier>();
        services.AddSingleton<IUiNotifier>(sp => sp.GetRequiredService<UiNotifier>());
        services.AddSingleton<WebDashboardService>();
        services.AddSingleton<FloatingWidgetService>();
        services.AddSingleton<DeviceWatchService>();
        services.AddSingleton<RetentionService>();
        services.AddSingleton<ScheduledRunService>();
        services.AddSingleton<SmartSummaryService>();
        services.AddSingleton<CliRunner>();
        services.AddSingleton<TaskSchedulerService>();
        services.AddSingleton<WeeklyReportService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<MonitoringViewModel>();
        services.AddSingleton<ToolsViewModel>();
        services.AddSingleton<TimelineViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<ReportsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<AppDiagnosticsViewModel>();
        services.AddSingleton<TrafficInspectorViewModel>();
        services.AddSingleton<SystemStatusViewModel>();
        services.AddSingleton<MainWindow>();

        return services;
    }
}
