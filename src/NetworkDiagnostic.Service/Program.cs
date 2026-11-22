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
// as the GUI or DPAPI-protected secrets (Telegram token, SNMP passwords) will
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

// Telegram /status in the service: providers are built from the engines
// directly (no view models exist here). Since v2.3.0 the /report provider
// reads the real session store — this host opens the same data.db as the GUI
// through Infrastructure (see the IDatabase registration above) — mirroring
// the GUI's provider, with the live engine summary as its fallback.
services.AddSingleton<TelegramStatusService>(sp => new TelegramStatusService(
    sp.GetRequiredService<ISettingsService>(),
    () =>
    {
        var engine = sp.GetRequiredService<MonitoringEngine>();
        var multi = sp.GetRequiredService<MultiTargetMonitor>();
        var snapshots = multi.Snapshots;
        var down = snapshots.Count(t => t.Status == TargetStatus.Down);
        var targets = snapshots.Count == 0
            ? "Multi-target monitoring: no targets configured."
            : $"Targets: {snapshots.Count - down}/{snapshots.Count} up, {down} down.";
        return $"Network status — monitoring: {engine.State}. {targets}";
    },
    http: null,
    targetsProvider: () =>
    {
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
        // /report (v2.3.0): the latest stored session summary from the shared
        // session store, exactly like the GUI's provider (the provider runs
        // on the Telegram polling thread, so the one-row read is awaited
        // inline); the live engine summary remains the fallback.
        try
        {
            var sessions = sp.GetRequiredService<ISessionStore>()
                .ListSessionsAsync(new SessionFilter(null, null, null, null, 1))
                .GetAwaiter().GetResult();
            if (sessions.Count > 0)
            {
                var last = sessions[0];
                return $"Latest session: {last.Name} ({last.Type}), started {last.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm}, " +
                       $"{last.SampleCount} sample(s)" +
                       (last.QualityScore is { } q ? $", quality {q}/100" : "") +
                       (last.AvgLatencyMs is { } avg ? $", avg latency {avg:F0} ms" : "") + ".";
            }
        }
        catch (Exception) { /* fall through to the live summary */ }
        var engine = sp.GetRequiredService<MonitoringEngine>();
        var multi = sp.GetRequiredService<MultiTargetMonitor>();
        return $"No stored sessions yet. Service monitor — engine: {engine.State}; multi-target: {multi.State} " +
               $"({multi.Snapshots.Count} target(s) tracked).";
    },
    diagnostics: sp.GetRequiredService<AppDiagnosticsLog>()));

services.AddHostedService<Worker>();

var host = builder.Build();
await host.Services.GetRequiredService<IDatabase>().InitializeAsync();
host.Run();
