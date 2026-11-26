using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.ComponentModel;
using System.Windows.Data;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Core.Search;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>One sidebar entry. <see cref="Title"/> is the stable English key;
/// <see cref="DisplayTitle"/> is the localized label actually shown (v2.0.0).
/// <see cref="IconPath"/> carries the 24x24 stroke geometry directly
/// (v2.7.0, Phase 0.3) — no title-matched triggers, no icon font.</summary>
public sealed partial class NavItem(string title, string iconPath, int index, string group) : ObservableObject
{
    public string Title { get; } = title;
    public string IconPath { get; } = iconPath;
    public int Index { get; } = index;
    public string Group { get; } = group;
    [ObservableProperty] private string _displayTitle = title;
}

/// <summary>Shell view model: sidebar navigation, status bar text, toast notifications.</summary>
public partial class MainViewModel : ObservableObject
{
    private readonly UiNotifier _notifier;

    private readonly ISettingsService? _settingsService;
    private readonly ISessionStore? _sessionStore;
    private readonly NetworkHealthService? _healthService;

    public MainViewModel(UiNotifier notifier, DashboardViewModel dashboard, DiagnosticsViewModel diagnostics,
        MonitoringViewModel monitoring, ToolsViewModel tools,
        TimelineViewModel timeline, HistoryViewModel history, ReportsViewModel reports,
        SettingsViewModel settings, AboutViewModel about, AppDiagnosticsViewModel appDiagnostics,
        TrafficInspectorViewModel trafficInspector, SystemStatusViewModel systemStatus,
        ISettingsService? settingsService = null, ISessionStore? sessionStore = null,
        NetworkHealthService? healthService = null)
    {
        _settingsService = settingsService;
        _sessionStore = sessionStore;
        _healthService = healthService;
        _notifier = notifier;
        _notifier.StatusRequested += message => App.Current.Dispatcher.InvokeAsync(() => StatusText = message);
        _notifier.ToastRequested += (message, severity) => _ = App.Current.Dispatcher.InvokeAsync(() => ShowToastInternal(message, severity));
        NavigationItems =
        [
            new NavItem("Dashboard", "M4,11 L12,4 L20,11 M6,9 L6,20 L18,20 L18,9", 0, "Monitoring"),
            new NavItem("Diagnostics", "M3,12 L7,12 L10,5 L14,19 L17,12 L21,12", 1, "Monitoring"),
            new NavItem("Live Monitoring", "M3,5 L21,5 L21,16 L3,16 Z M9,20 L15,20 M12,16 L12,20", 2, "Monitoring"),
            new NavItem("Tools", "M4,7 L20,7 M4,12 L20,12 M4,17 L20,17 M14,7 m-2,0 a2,2 0 1,0 4,0 a2,2 0 1,0 -4,0 M9,12 m-2,0 a2,2 0 1,0 4,0 a2,2 0 1,0 -4,0 M16,17 m-2,0 a2,2 0 1,0 4,0 a2,2 0 1,0 -4,0", 3, "Analysis"),
            new NavItem("Event Timeline", "M12,12 m-9,0 a9,9 0 1,0 18,0 a9,9 0 1,0 -18,0 M12,7 L12,12 L15.5,14", 4, "Analysis"),
            new NavItem("History", "M8,7 L20,7 M8,12 L20,12 M8,17 L20,17 M4,7 m-1.5,0 a1.5,1.5 0 1,0 3,0 a1.5,1.5 0 1,0 -3,0 M4,12 m-1.5,0 a1.5,1.5 0 1,0 3,0 a1.5,1.5 0 1,0 -3,0 M4,17 m-1.5,0 a1.5,1.5 0 1,0 3,0 a1.5,1.5 0 1,0 -3,0", 5, "System"),
            new NavItem("Reports", "M6,3 L14,3 L18,7 L18,21 L6,21 Z M14,3 L14,7 L18,7 M9,12 L15,12 M9,16 L15,16", 6, "System"),
            new NavItem("Settings", "M12,12 m-3.5,0 a3.5,3.5 0 1,0 7,0 a3.5,3.5 0 1,0 -7,0 M12,3 L12,6.5 M12,17.5 L12,21 M3,12 L6.5,12 M17.5,12 L21,12 M5.6,5.6 L8,8 M16,16 L18.4,18.4 M18.4,5.6 L16,8 M8,16 L5.6,18.4", 7, "System"),
            new NavItem("About", "M12,12 m-9,0 a9,9 0 1,0 18,0 a9,9 0 1,0 -18,0 M12,11 L12,17 M12,7.5 m-1.2,0 a1.2,1.2 0 1,0 2.4,0 a1.2,1.2 0 1,0 -2.4,0", 8, "System"),
            new NavItem("Diagnostics Log", "M6,3 L18,3 L18,21 L6,21 Z M9,8 L15,8 M9,12 L15,12 M9,16 L12,16", 9, "System"),
            new NavItem("Traffic Inspector", "M12,12 m-7,0 a7,7 0 1,0 14,0 a7,7 0 1,0 -14,0 M12,12 m-1.5,0 a1.5,1.5 0 1,0 3,0 a1.5,1.5 0 1,0 -3,0 M12,12 L17,7", 10, "Analysis"),
            new NavItem("System Status", "M4,5 L20,5 L20,10 L4,10 Z M4,14 L20,14 L20,19 L4,19 Z M7,7.5 m-1,0 a1,1 0 1,0 2,0 a1,1 0 1,0 -2,0 M7,16.5 m-1,0 a1,1 0 1,0 2,0 a1,1 0 1,0 -2,0", 11, "System")
        ];
        RefreshLocalizedTitles();
        NavigationView = CollectionViewSource.GetDefaultView(NavigationItems);
        NavigationView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItem.Group)));
        _dashboard = dashboard; _diagnostics = diagnostics; _monitoring = monitoring;
        _tools = tools; _timeline = timeline;
        _history = history; _reports = reports; _settings = settings; _about = about;
        _appDiagnostics = appDiagnostics; _trafficInspector = trafficInspector; _systemStatus = systemStatus;
        _currentViewModel = dashboard;
    }

    public IReadOnlyList<NavItem> NavigationItems { get; }

    /// <summary>Grouped view over <see cref="NavigationItems"/> for the sidebar (Monitoring / Analysis / System).</summary>
    public ICollectionView NavigationView { get; }

    /// <summary>Sidebar expanded (labels visible) vs collapsed to icons-only. Session-only state (v2.0.0).</summary>
    [ObservableProperty] private bool _sidebarExpanded = true;

    /// <summary>True while the local web dashboard is running (status-bar dot).</summary>
    [ObservableProperty] private bool _dashboardRunning;
    /// <summary>Status-bar text for the web dashboard, e.g. "Web dashboard: http://localhost:8787/".</summary>
    [ObservableProperty] private string _dashboardStatusText = "";
    /// <summary>Version chip text, from the assembly version (never a literal).</summary>
#pragma warning disable CA1822 // XAML-bound instance property ({Binding VersionText}); must stay an instance member.
    public string VersionText => "v" + UpdateService.CurrentVersion;
#pragma warning restore CA1822

    /// <summary>Called by the shell on a timer to keep the status-bar dashboard dot current.</summary>
    public void RefreshDashboardState(bool running, string url)
    {
        DashboardRunning = running;
        DashboardStatusText = running ? $"Web dashboard: {url}" : "Web dashboard stopped";
    }

    // ---- v2.7.0 (Phase 2): global network health bar ---------------------
    // Score → band mapping (HealthBandMapping, next to the scorer):
    // ≥85 Excellent · 70–84 Good · 50–69 Degraded · <50 Poor · no live
    // data = NoData. The score itself is IQualityScorer output over the
    // live signals assembled by NetworkHealthInputBuilder (MonitoringEngine
    // samples, multi-target tracker snapshots as fallback) — no second
    // formula anywhere in this layer.

    /// <summary>Current health score 0–100, or null in the NoData state.</summary>
    [ObservableProperty] private int? _healthScore;
    /// <summary>Score as display text ("—" when there is no data).</summary>
    [ObservableProperty] private string _healthScoreText = "—";
    /// <summary>Localized plain-language status word for the current band.</summary>
    [ObservableProperty] private string _healthStatusText = "";
    /// <summary>Band name ("Excellent"/"Good"/"Degraded"/"Poor"/"NoData");
    /// the shell's health-bar dot colours itself via DataTriggers on this.</summary>
    [ObservableProperty] private string _healthBandName = nameof(HealthBand.NoData);
    /// <summary>Active settings-profile name shown in the health bar
    /// (v2.7.0, Phase 2 §2.5): the persisted
    /// AppSettings.ActiveSettingsProfileName, or the localized "Default"
    /// when no stored profile is active. Recomputed on every health
    /// refresh, so a profile switch shows up without a restart.</summary>
    [ObservableProperty] private string _activeProfileName = "";
    /// <summary>True while AppSettings.LowResourceMode is on; drives the
    /// health-bar indicator chip (visible only in that state).</summary>
    [ObservableProperty] private bool _lowResourceModeActive;

    /// <summary>Re-evaluates the health bar from the live signals. Called by
    /// the shell's health timer (every few seconds) and on language change.</summary>
    public void RefreshNetworkHealth()
    {
        LowResourceModeActive = _settingsService?.Current.LowResourceMode ?? false;
        var (score, band) = _healthService?.Evaluate() ?? (null, HealthBand.NoData);
        HealthScore = score;
        HealthBandName = band.ToString();
        HealthScoreText = score?.ToString(CultureInfo.InvariantCulture) ?? "—";
        HealthStatusText = band switch
        {
            HealthBand.Excellent => LocalizationService.Get("Str.Health.Excellent", "Excellent"),
            HealthBand.Good => LocalizationService.Get("Str.Health.Good", "Good"),
            HealthBand.Degraded => LocalizationService.Get("Str.Health.Degraded", "Degraded"),
            HealthBand.Poor => LocalizationService.Get("Str.Health.Poor", "Poor"),
            _ => LocalizationService.Get("Str.Health.NoData", "No data")
        };
        var activeProfile = _settingsService?.Current.ActiveSettingsProfileName?.Trim();
        ActiveProfileName = string.IsNullOrEmpty(activeProfile)
            ? LocalizationService.Get("Str.Health.Profile.Default", "Default")
            : activeProfile;
    }

    /// <summary>Re-resolves every sidebar label + group header from the active string dictionary.</summary>
    public void RefreshLocalizedTitles()
    {
        foreach (var item in NavigationItems)
            item.DisplayTitle = LocalizationService.Get("Str.Nav." + item.Title.Replace(" ", ""), item.Title);
        GroupMonitoring = LocalizationService.Get("Str.Group.Monitoring", "MONITORING");
        GroupAnalysis = LocalizationService.Get("Str.Group.Analysis", "ANALYSIS");
        GroupSystem = LocalizationService.Get("Str.Group.System", "SYSTEM");
        // The health bar's status word / profile default are code-built
        // localized text too — re-resolve them with the titles.
        RefreshNetworkHealth();
        OnPropertyChanged(nameof(NavigationView));
    }

    [ObservableProperty] private string _groupMonitoring = "MONITORING";
    [ObservableProperty] private string _groupAnalysis = "ANALYSIS";
    [ObservableProperty] private string _groupSystem = "SYSTEM";

    /// <summary>Group header text for a group key, localized.</summary>
    public string GroupHeader(string group) => group switch
    {
        "Analysis" => GroupAnalysis,
        "System" => GroupSystem,
        _ => GroupMonitoring
    };

    /// <summary>Navigates to a page by nav index (quick-run / dashboard CTA).</summary>
    public void NavigateTo(int index) => SelectedNavIndex = index;

    [ObservableProperty] private ObservableObject _currentViewModel;
    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private string _statusText = "Ready.";

    private readonly DashboardViewModel _dashboard;
    private readonly DiagnosticsViewModel _diagnostics;
    private readonly MonitoringViewModel _monitoring;
    private readonly ToolsViewModel _tools;
    private readonly TimelineViewModel _timeline;
    private readonly HistoryViewModel _history;
    private readonly ReportsViewModel _reports;
    private readonly SettingsViewModel _settings;
    private readonly AboutViewModel _about;
    private readonly AppDiagnosticsViewModel _appDiagnostics;
    private readonly TrafficInspectorViewModel _trafficInspector;
    private readonly SystemStatusViewModel _systemStatus;

    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    // ---- v2.6.0 (item 7): global search across monitor targets, LAN
    // devices and history events. Pure matching lives in Core
    // (GlobalSearch); this layer only gathers items from existing
    // settings/session data — no new storage.
    [ObservableProperty] private string _globalSearchText = "";
    public ObservableCollection<GlobalSearchResultRow> GlobalSearchResults { get; } = [];
    public bool HasGlobalSearchResults => GlobalSearchResults.Count > 0;

    [RelayCommand]
    public async Task SearchGlobalAsync()
    {
        GlobalSearchResults.Clear();
        OnPropertyChanged(nameof(HasGlobalSearchResults));
        if (string.IsNullOrWhiteSpace(GlobalSearchText)) return;
        var items = new List<GlobalSearchItem>();
        if (_settingsService is not null)
        {
            var s = _settingsService.Current;
            items.Add(new GlobalSearchItem(GlobalSearchResultKind.Target,
                "Internet probe", s.InternetProbeHost ?? "", 2));
            items.Add(new GlobalSearchItem(GlobalSearchResultKind.Target,
                "DNS probe", s.DnsProbeHost ?? "", 2));
            items.Add(new GlobalSearchItem(GlobalSearchResultKind.Target,
                "HTTP probe", s.HttpProbeUrl ?? "", 2));
            foreach (var target in s.MonitorTargets ?? [])
                items.Add(new GlobalSearchItem(GlobalSearchResultKind.Target,
                    target.Name ?? "", $"{target.Host} {target.Group}", 2));
            foreach (var profile in s.MonitoringProfiles ?? [])
                items.Add(new GlobalSearchItem(GlobalSearchResultKind.Target,
                    profile.Name ?? "", profile.InternetHost ?? "", 2));
        }
        if (_sessionStore is not null)
        {
            try
            {
                var sessions = await _sessionStore.ListSessionsAsync(
                    new SessionFilter(null, null, null, null, 20));
                foreach (var summary in sessions.Take(5))
                {
                    var detail = await _sessionStore.GetSessionDetailAsync(summary.Id);
                    if (detail is null) continue;
                    foreach (var host in detail.LanHosts)
                        items.Add(new GlobalSearchItem(GlobalSearchResultKind.LanDevice,
                            host.Address ?? "", $"{host.Hostname} {host.MacAddress} {host.Vendor}", 5));
                    foreach (var ev in detail.Events)
                        items.Add(new GlobalSearchItem(GlobalSearchResultKind.HistoryEvent,
                            ev.Target ?? "", $"{ev.CategoryName} {ev.SeverityName} {ev.Message}", 5));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                StatusText = "Global search could not read history: " + ex.Message;
            }
        }
        foreach (var hit in GlobalSearch.Search(GlobalSearchText, items))
            GlobalSearchResults.Add(new GlobalSearchResultRow(
                hit.Kind.ToString(), hit.Title, hit.Detail, hit.NavIndex));
        OnPropertyChanged(nameof(HasGlobalSearchResults));
    }

    [RelayCommand]
    public void OpenGlobalSearchResult(GlobalSearchResultRow? row)
    {
        if (row is not null) NavigateTo(row.NavIndex);
    }

    partial void OnSelectedNavIndexChanged(int value)
    {
        CurrentViewModel = value switch
        {
            1 => _diagnostics,
            2 => _monitoring,
            3 => _tools,
            4 => _timeline,
            5 => _history,
            6 => _reports,
            7 => _settings,
            8 => _about,
            9 => _appDiagnostics,
            10 => _trafficInspector,
            11 => _systemStatus,
            _ => _dashboard
        };
        if (CurrentViewModel is AppDiagnosticsViewModel ad) ad.Refresh();
        if (CurrentViewModel is SystemStatusViewModel ss) ss.Refresh();
        if (CurrentViewModel is HistoryViewModel h) _ = h.RefreshAsync();
        if (CurrentViewModel is TimelineViewModel t) _ = t.RefreshAsync();
        if (CurrentViewModel is DashboardViewModel d) _ = d.RefreshAsync();
    }

    public void SetStatus(string message) => _notifier.SetStatus(message);

    public void ShowToast(string message, string severity) => _notifier.ShowToast(message, severity);

    private void ShowToastInternal(string message, string severity)
    {
        var toast = new ToastMessage(message, severity);
        Toasts.Insert(0, toast);
        while (Toasts.Count > 3) Toasts.RemoveAt(Toasts.Count - 1);
        _ = DismissLater(toast);
    }

    private static async Task DismissLater(ToastMessage toast)
    {
        await Task.Delay(6000);
        _ = App.Current.Dispatcher.InvokeAsync(() =>
        {
            var main = App.GetService<MainViewModel>();
            main.Toasts.Remove(toast);
        });
    }
}

public sealed record ToastMessage(string Message, string Severity)
{
    public string Color => Severity switch
    {
        "Critical" => "#D95757",
        "Warning" => "#D9A13B",
        "Informational" => "#5B9BD5",
        _ => "#37B26C"
    };
}

/// <summary>One global-search hit row (v2.6.0, item 7).</summary>
public sealed record GlobalSearchResultRow(string Kind, string Title, string Detail, int NavIndex);
