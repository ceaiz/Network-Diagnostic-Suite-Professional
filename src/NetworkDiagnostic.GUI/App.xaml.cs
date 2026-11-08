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
    private bool _exitStarted;

    /// <summary>True once a real exit has begun (used by MainWindow to skip hide-to-tray).</summary>
    public bool ExitStarted => _exitStarted;

    public static T GetService<T>() where T : class =>
        ((App)Current)._services!.GetService<T>()
        ?? throw new InvalidOperationException($"Service {typeof(T).Name} is not registered.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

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
        services.AddSingleton<NetworkInventoryService>();
        services.AddSingleton<INetworkInventoryService>(sp => sp.GetRequiredService<NetworkInventoryService>());
        services.AddSingleton<ILanDiscoveryService>(sp => new LanDiscoveryService(sp.GetRequiredService<INetworkInventoryService>(),
            new DnsService(sp.GetRequiredService<INetworkInventoryService>())));
        services.AddSingleton<DnsCache>();
        services.AddSingleton<GeoIpService>();
        services.AddSingleton<WhoisService>();
        services.AddSingleton<WiFiSurveyService>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<IAnalyticsEngine, AnalyticsEngine>();
        services.AddSingleton<IQualityScorer, QualityScorer>();
        services.AddSingleton<ITopologyService, TopologyService>();
        services.AddSingleton<DiagnosticOrchestrator>();
        services.AddSingleton<MonitoringEngine>();
        services.AddSingleton<ReportService>();

        services.AddSingleton<ThemeService>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<UiNotifier>();
        services.AddSingleton<IUiNotifier>(sp => sp.GetRequiredService<UiNotifier>());
        services.AddSingleton<WebDashboardService>();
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

        var theme = _services.GetRequiredService<ThemeService>();
        theme.ApplyFromSettings();

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();

        // Tray icon is created only after the window exists so the shell has both surfaces.
        var tray = _services.GetRequiredService<TrayService>();
        tray.ShowRequested += () => Dispatcher.Invoke(ShowMainWindow);
        tray.ExitRequested += () => Dispatcher.Invoke(RequestFullExit);

        var settings = _services.GetRequiredService<ISettingsService>().Current;
        if (settings.DashboardEnabled)
            _ = _services.GetRequiredService<WebDashboardService>().StartAsync();

        if (settings.CheckUpdatesOnStart)
            _ = CheckForUpdatesAsync(delaySeconds: 15);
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
        catch (Exception)
        {
            // Update checks must never interfere with the running app.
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
    /// Real exit: disposes the tray icon first (no ghost tray/taskbar icons), stops the
    /// web dashboard and monitoring engine, then shuts the application down. WPF keeps no
    /// background threads alive afterwards because every service owns only background work.
    /// </summary>
    public void RequestFullExit()
    {
        if (_exitStarted) return;
        _exitStarted = true;
        try
        {
            var logger = _services?.GetService<ILogger<App>>();
            logger?.LogInformation("Application exit requested — disposing tray, dashboard and services");

            (_services?.GetService<MainWindow>())?.PrepareRealExit();
            _services?.GetService<TrayService>()?.Dispose();
            var dashboard = _services?.GetService<WebDashboardService>();
            if (dashboard is not null && dashboard.IsRunning)
                dashboard.StopAsync().GetAwaiter().GetResult();
            var monitor = _services?.GetService<MonitoringEngine>();
            if (monitor is not null && monitor.State != MonitoringState.Stopped)
                monitor.StopAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Shutdown must never hang on a failing background service.
        }
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exitStarted) RequestFullExit();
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
}
