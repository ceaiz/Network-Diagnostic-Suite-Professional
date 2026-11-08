using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Scoring;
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

namespace NetworkDiagnostic.GUI;

public partial class App : Application
{
    private ServiceProvider? _services;

    public static T GetService<T>() where T : class =>
        ((App)Current)._services!.GetService<T>()
        ?? throw new InvalidOperationException($"Service {typeof(T).Name} is not registered.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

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
        services.AddSingleton<IMeasurementPersistence, MeasurementWriter>();
        services.AddSingleton<MeasurementWriter>();
        services.AddSingleton<IEventRecorder, EventRepository>();
        services.AddSingleton<EventRepository>();
        services.AddSingleton<ISettingsService, JsonSettingsService>();

        services.AddSingleton<IPingService, PingService>();
        services.AddSingleton<IDnsService, DnsService>();
        services.AddSingleton<ITracerouteService, TracerouteService>();
        services.AddSingleton<ITcpPortService, TcpPortService>();
        services.AddSingleton<IHttpProbeService, HttpProbeService>();
        services.AddSingleton<IBandwidthTestService, BandwidthTestService>();
        services.AddSingleton<IPathMtuService, PathMtuService>();
        services.AddSingleton<INetworkInventoryService, NetworkInventoryService>();
        services.AddSingleton<ILanDiscoveryService>(sp => new LanDiscoveryService(sp.GetRequiredService<INetworkInventoryService>(),
            new DnsService(sp.GetRequiredService<INetworkInventoryService>())));
        services.AddSingleton<IWifiAnalyzerService, WiFiAnalyzerService>();
        services.AddSingleton<IGeoIpService, GeoIpService>();
        services.AddSingleton<IAnalyticsEngine, AnalyticsEngine>();
        services.AddSingleton<IQualityScorer, QualityScorer>();
        services.AddSingleton<ITopologyService, TopologyService>();
        services.AddSingleton<DiagnosticOrchestrator>();
        services.AddSingleton<MonitoringEngine>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<LocalDashboardService>();

        services.AddSingleton<ThemeService>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<UiNotifier>();
        services.AddSingleton<IUiNotifier>(sp => sp.GetRequiredService<UiNotifier>());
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
        services.AddSingleton<MainWindow>();

        _services = services.BuildServiceProvider();

        try
        {
            await _services.GetRequiredService<IDatabase>().InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Database initialization failed:\n{ex.Message}", "Startup error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // v1.2.0: honour the DNS cache settings before any service issues queries.
        try
        {
            var s = _services.GetRequiredService<ISettingsService>().Current;
            DnsService.CacheEnabled = s.EnableDnsCache;
            DnsService.CacheTtlSeconds = Math.Clamp(s.DnsCacheSeconds, 5, 3600);
        }
        catch (Exception) { /* defaults already enabled; settings are optional */ }

        var theme = _services.GetRequiredService<ThemeService>();
        theme.ApplyFromSettings();

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();

        WireTray(window);
        StartDashboardIfConfigured();
        _ = CheckForUpdatesAsync();
    }

    private void WireTray(Window window)
    {
        var tray = _services!.GetRequiredService<TrayService>();
        var monitor = _services.GetRequiredService<MonitoringEngine>();
        tray.Initialize(window);
        monitor.StateChanged += (_, _) => Dispatcher.InvokeAsync(tray.RefreshMonitorLabel);
        monitor.AlertRaised += (_, alert) => Dispatcher.InvokeAsync(() =>
            tray.AlertBalloon($"Network alert — {alert.SeverityName}", alert.Message));
        tray.RefreshMonitorLabel();
    }

    private void StartDashboardIfConfigured()
    {
        var settings = _services!.GetRequiredService<ISettingsService>().Current;
        if (settings.DashboardAutoStart) _services.GetRequiredService<LocalDashboardService>().Start();
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var settings = _services!.GetRequiredService<ISettingsService>().Current;
            if (!settings.UpdateCheckEnabled) return;
            var current = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            var info = await UpdateChecker.CheckAsync(settings.GitHubRepo, current);
            if (info is { IsNewer: true })
                Dispatcher.Invoke(() => _services.GetRequiredService<IUiNotifier>().ShowToast(
                    $"Version {info.LatestVersion} is available on GitHub Releases.", "Informational"));
        }
        catch (Exception) { /* update check is best-effort and must never disturb startup */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _services?.GetService<TrayService>()?.Dispose();
            _services?.GetService<LocalDashboardService>()?.Stop();
            var monitor = _services?.GetService<MonitoringEngine>();
            if (monitor is not null && monitor.State != MonitoringState.Stopped)
                monitor.StopAsync().GetAwaiter().GetResult();
        }
        catch (Exception) { /* shutdown must never hang on monitoring */ }
        _services?.Dispose();
        base.OnExit(e);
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

    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            try { _services?.GetService<ILogger<App>>()?.LogCritical(ex, "Fatal non-UI exception"); } catch { }
    }
}
