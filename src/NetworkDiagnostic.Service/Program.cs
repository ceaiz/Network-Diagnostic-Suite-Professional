using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.Infrastructure.Database;
using NetworkDiagnostic.Infrastructure.Logging;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Reporting;
using NetworkDiagnostic.Service;

// Network Diagnostic Monitor — headless Windows Service host (v2.2.0).
// Mirrors the non-UI subset of the GUI composition root (App.xaml.cs) so the
// machine keeps monitoring with no user logged on: engine + multi-target
// alerts flow to the same NotificationService, and settings/database are the
// GUI's own files (explicit app-data directory below), so the two hosts read
// and write one configuration — run the service under the SAME user account
// as the GUI or DPAPI-protected secrets (webhook URL, SNMP passwords) will
// read back empty (see install-service.ps1).

var appData = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "NetworkDiagnosticSuiteProfessional");
Directory.CreateDirectory(appData);

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "Network Diagnostic Monitor");
builder.Logging.AddProvider(new JsonFileLoggerProvider(Path.Combine(appData, "logs")));

var services = builder.Services;
services.AddSingleton<IDatabase>(sp => new Database(
    Path.Combine(appData, "data.db"), sp.GetRequiredService<ILogger<Database>>()));
services.AddSingleton<ISessionStore, SessionRepository>();
services.AddSingleton<MeasurementWriter>();
services.AddSingleton<IMeasurementPersistence>(sp => sp.GetRequiredService<MeasurementWriter>());
services.AddSingleton<EventRepository>();
services.AddSingleton<IEventRecorder>(sp => sp.GetRequiredService<EventRepository>());
// Explicit directory: the same settings.json the GUI reads/writes.
services.AddSingleton<ISettingsService>(sp => new JsonSettingsService(appData, null,
    sp.GetRequiredService<AppDiagnosticsLog>()));
services.AddSingleton<AppDiagnosticsLog>();
services.AddSingleton<INotificationService>(sp =>
    new NotificationService(sp.GetRequiredService<ISettingsService>(), null,
        sp.GetRequiredService<AppDiagnosticsLog>()));
// v2.6.0 (Phase 2): smart-brain composition, mirroring the GUI host — the
// engines pick the detector + baseline provider up through their optional
// constructor parameters. Construction touches no database (baseline
// learning is lazy and failure-tolerant), so a DB problem leaves the
// engines running anomaly-silent instead of failing the host. No desktop
// notification service here: session 0 has no desktop or audio session.
services.AddSingleton<IBaselineSource>(sp => new BaselineRepository(
    sp.GetRequiredService<IDatabase>()));
services.AddSingleton<IBaselineProvider>(sp => new CachedBaselineProvider(
    sp.GetRequiredService<IBaselineSource>()));
services.AddSingleton<AnomalyDetector>();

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
services.AddSingleton<MultiTargetMonitor>();
services.AddSingleton<SpeedTestService>(_ => new SpeedTestService(Path.Combine(appData, "speedtest-history.json")));
services.AddSingleton<SnmpMonitorService>();
services.AddSingleton<PacketCaptureService>();
services.AddSingleton<HistoryTrendRepository>();
services.AddSingleton<GeoIpService>();
services.AddSingleton<WhoisService>();
services.AddSingleton<WiFiSurveyService>();
services.AddSingleton<WakeOnLanService>();
services.AddSingleton<NtpService>();
services.AddSingleton<IAnalyticsEngine>(sp => new AnalyticsEngine(
    new ServiceHistoryTrendAdapter(sp.GetRequiredService<HistoryTrendRepository>())));
services.AddSingleton<IQualityScorer, QualityScorer>();
services.AddSingleton<ITopologyService, TopologyService>();
services.AddSingleton<DiagnosticOrchestrator>();
services.AddSingleton<MonitoringEngine>();
services.AddSingleton<ReportService>();

services.AddHostedService<Worker>();

var host = builder.Build();
await host.Services.GetRequiredService<IDatabase>().InitializeAsync();
host.Run();
