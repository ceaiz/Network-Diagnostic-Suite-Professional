using System.IO;
using Microsoft.Extensions.DependencyInjection;
using NetworkDiagnostic.GUI;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.GUI.ViewModels;
using Xunit;

namespace GuiPerformanceTests;

/// <summary>
/// v2.7.1 (hotfix Phase 1, item 4) — DI composition test. Builds the
/// container through AppServices, the SAME registration code path the
/// app itself uses (App.OnStartup calls AppServices.BuildServiceProvider),
/// then resolves EVERY registered service and every navigation
/// view-model + MainWindow. A missing registration or a throwing
/// constructor fails this test — the class of defect that can leave a
/// whole section dead in the composed app while unit tests stay green.
///
/// Authoring note (honest scope): against the v2.7.0 baseline
/// registrations this test PASSES — verified during the hotfix by
/// resolving the baseline registration block verbatim in a harness:
/// every service resolved, so the 2.7.0 regressions were not a missing
/// registration. The test exists so a future removal cannot silently
/// break composition again.
/// </summary>
[Collection(AppHostCollectionDefinition.Name)]
public sealed class CompositionTests
{
    // v3.0.0 (CI #157): some view-model constructors reach the STATIC
    // App.GetService<T>() during construction (SettingsViewModel's
    // ctor → LoadFromSettings → RefreshDashboardStatus →
    // App.GetService<WebDashboardService>()). The real app installs
    // its provider into App._services in OnStartup before any VM
    // exists, so composition only works against an installed
    // provider. These tests built a private provider but never
    // installed it — they passed in 2.9.2 CI by execution-order luck
    // (an earlier host's provider was still installed) and failed in
    // 3.0.0 when the enlarged AppHost population changed the order.
    // Harness defect, not a product defect: install the built
    // provider exactly as OnStartup does, restore afterwards.
    private static System.Reflection.FieldInfo ServicesField { get; } =
        typeof(App).GetField("_services", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("App._services field not found.");

    private static void InstallProvider(IServiceProvider provider) =>
        ServicesField.SetValue(System.Windows.Application.Current, provider);

    private static void RestoreProvider() =>
        ServicesField.SetValue(System.Windows.Application.Current, null);

    [Fact]
    public void EveryRegisteredService_Resolves()
    {
        var failures = StaAppHost.Run(() =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-composition-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            var services = AppServices.CreateServices(appData);
            using var provider = services.BuildServiceProvider();
            InstallProvider(provider);
            var failures = new List<string>();
            foreach (var descriptor in services)
            {
                var type = descriptor.ServiceType;
                // Open generics (ILogger<T>, IOptions<T>) resolve closed at
                // their use sites; resolving the open form is not meaningful.
                if (type.IsGenericTypeDefinition) continue;
                object? instance;
                try
                {
                    instance = provider.GetService(type);
                }
                catch (Exception ex)
                {
                    failures.Add($"{type.FullName}: {ex}");
                    continue;
                }
                if (instance is null)
                    failures.Add($"{type.FullName}: resolved to null");
            }
            RestoreProvider();
            return failures;
        });
        Assert.True(failures.Count == 0,
            "Composition failures:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void EveryNavigationViewModel_AndMainWindow_Resolve()
    {
        var failures = StaAppHost.Run(() =>
        {
            var appData = Path.Combine(Path.GetTempPath(), "ndsp-composition-nav-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(appData);
            using var provider = AppServices.BuildServiceProvider(appData);
            InstallProvider(provider);
            Type[] navigation =
            [
                typeof(MainViewModel),
                typeof(DashboardViewModel),
                typeof(DiagnosticsViewModel),
                typeof(MonitoringViewModel),
                typeof(ToolsViewModel),
                typeof(TimelineViewModel),
                typeof(HistoryViewModel),
                typeof(ReportsViewModel),
                typeof(SettingsViewModel),
                typeof(AboutViewModel),
                typeof(AppDiagnosticsViewModel),
                typeof(TrafficInspectorViewModel),
                typeof(SystemStatusViewModel),
                typeof(MainWindow),
            ];
            var failures = new List<string>();
            foreach (var type in navigation)
            {
                try
                {
                    if (provider.GetService(type) is null)
                        failures.Add($"{type.Name}: resolved to null");
                }
                catch (Exception ex)
                {
                    failures.Add($"{type.Name}: {ex}");
                }
            }
            RestoreProvider();
            return failures;
        });
        Assert.True(failures.Count == 0,
            "Navigation composition failures:\n" + string.Join("\n", failures));
    }
}
