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
    private TrayService? _tray;
    private WebDashboardService? _dashboard;

    public static T GetService<T>() where T : class =>
        ((App)Current)._services!.GetService<T>()
        ?? throw new InvalidOperationException($"Service {typeof(T).Name} is not registered.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        // Last-resort handler for non-UI threads: log the crash before the process dies.
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkDiagnosticSuiteProfessional");
        var logDir = Path.Combine(appData, "logs");
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new JsonFileLoggerProvider(logDir));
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
        services.AddSingleton<DnsService>();
        // Cached wrapper (5-minute TTL) speeds up repeated lookups; toggleable in Settings.
        services.AddSingleton<IDnsService>(sp => new CachedDnsService(sp.GetRequiredService<DnsService>(),
            TimeSpan.FromMinutes(5)));
        services.AddSingleton<ITracerouteService, TracerouteService>();
        services.AddSingleton<ITcpPortService, TcpPortService>();
        services.AddSingleton<IHttpProbeService, HttpProbeService>();
        services.AddSingleton<IBandwidthTestService, BandwidthTestService>();
        services.AddSingleton<IPathMtuService, PathMtuService>();
        services.AddSingleton<INetworkInventoryService, NetworkInventoryService>();
        services.AddSingleton<ILanDiscoveryService>(sp => new LanDiscoveryService(sp.GetRequiredService<INetworkInventoryService>(),
            new DnsService(sp.GetRequiredService<INetworkInventoryService>())));
        services.AddSingleton<WiFiAnalyzerService>();
        services.AddSingleton<GeoIpService>();
        services.AddSingleton<IAnalyticsEngine, AnalyticsEngine>();
        services.AddSingleton<IQualityScorer, QualityScorer>();
        services.AddSingleton<ITopologyService, TopologyService>();
        services.AddSingleton<DiagnosticOrchestrator>();
        services.AddSingleton<MonitoringEngine>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<UpdateService>();

        services.AddSingleton<ThemeService>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<UiNotifier>();
        services.AddSingleton<IUiNotifier>(sp => sp.GetRequiredService<UiNotifier>());
        services.AddSingleton<TrayService>();
        services.AddSingleton<WebDashboardService>();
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

        var logger = _services.GetRequiredService<ILogger<App>>();
        logger.LogInformation("Application started — version {Version}, .NET {Runtime}",
            UpdateService.CurrentVersion, Environment.Version);

        var theme = _services.GetRequiredService<ThemeService>();
        theme.ApplyFromSettings();

        // Runtime services driven by settings.
        _tray = _services.GetRequiredService<TrayService>();
        if (_tray is not null && _services.GetRequiredService<ISettingsService>().Current.ShowTrayIcon)
            _tray.Create();
        _dashboard = _services.GetRequiredService<WebDashboardService>();
        var settingsService = _services.GetRequiredService<ISettingsService>();
        if (settingsService.Current.WebDashboardEnabled)
        {
            try { await _dashboard.StartAsync(); }
            catch (Exception ex) { logger.LogWarning(ex, "Web dashboard failed to start on port {Port}", settingsService.Current.WebDashboardPort); }
        }
        settingsService.SettingsChanged += OnSettingsChanged;

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    /// <summary>Applies tray/dashboard changes immediately after the user saves Settings.</summary>
    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_tray is not null)
        {
            if (settings.ShowTrayIcon) _tray.Create();
        }
        if (_dashboard is not null)
        {
            if (settings.WebDashboardEnabled && !_dashboard.IsRunning)
                _ = _dashboard.StartAsync();
            else if (!settings.WebDashboardEnabled && _dashboard.IsRunning)
                _ = _dashboard.StopAsync();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            var monitor = _services?.GetService<MonitoringEngine>();
            if (monitor is not null && monitor.State != MonitoringState.Stopped)
                monitor.StopAsync().GetAwaiter().GetResult();
        }
        catch (Exception) { /* shutdown must never hang on monitoring */ }
        try
        {
            _dashboard?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception) { }
        try
        {
            _tray?.Dispose(); // remove the tray icon BEFORE the process dies
        }
        catch (Exception) { }
        try
        {
            _services?.GetService<ILogger<App>>()?.LogInformation("Application exiting");
        }
        catch (Exception) { }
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
        try
        {
            if (e.ExceptionObject is Exception ex)
                _services?.GetService<ILogger<App>>()?.LogCritical(ex, "Fatal non-UI exception (terminating: {Terminating})", e.IsTerminating);
        }
        catch { /* nothing more we can do while crashing */ }
    }
}
