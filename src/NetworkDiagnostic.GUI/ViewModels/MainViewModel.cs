using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.ComponentModel;
using System.Windows.Data;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>One sidebar entry. <see cref="Title"/> is the stable English key the
/// icon triggers in MainWindow.xaml match on; <see cref="DisplayTitle"/> is the
/// localized label actually shown (v2.0.0).</summary>
public sealed partial class NavItem(string title, string glyph, int index, string group) : ObservableObject
{
    public string Title { get; } = title;
    public string Glyph { get; } = glyph;
    public int Index { get; } = index;
    public string Group { get; } = group;
    [ObservableProperty] private string _displayTitle = title;
}

/// <summary>Shell view model: sidebar navigation, status bar text, toast notifications.</summary>
public partial class MainViewModel : ObservableObject
{
    private readonly UiNotifier _notifier;

    public MainViewModel(UiNotifier notifier, DashboardViewModel dashboard, DiagnosticsViewModel diagnostics,
        MonitoringViewModel monitoring, TopologyViewModel topology, ToolsViewModel tools, AnalyticsViewModel analytics,
        TimelineViewModel timeline, HistoryViewModel history, ReportsViewModel reports,
        SettingsViewModel settings, AboutViewModel about, AppDiagnosticsViewModel appDiagnostics,
        TrafficInspectorViewModel trafficInspector)
    {
        _notifier = notifier;
        _notifier.StatusRequested += message => App.Current.Dispatcher.InvokeAsync(() => StatusText = message);
        _notifier.ToastRequested += (message, severity) => _ = App.Current.Dispatcher.InvokeAsync(() => ShowToastInternal(message, severity));
        NavigationItems =
        [
            new NavItem("Dashboard", "\uE80F", 0, "Monitoring"),
            new NavItem("Diagnostics", "\uE9F9", 1, "Monitoring"),
            new NavItem("Live Monitoring", "\uE7F4", 2, "Monitoring"),
            new NavItem("Topology", "\uF265", 3, "Analysis"),
            new NavItem("Tools", "\uE77B", 4, "Analysis"),
            new NavItem("Analytics", "\uE9D2", 5, "Analysis"),
            new NavItem("Event Timeline", "\uE7C1", 6, "Analysis"),
            new NavItem("History", "\uE81C", 7, "System"),
            new NavItem("Reports", "\uE8A5", 8, "System"),
            new NavItem("Settings", "\uE713", 9, "System"),
            new NavItem("About", "\uE946", 10, "System"),
            new NavItem("Diagnostics Log", "\uE9D9", 11, "System"),
            new NavItem("Traffic Inspector", "\uE774", 12, "Analysis")
        ];
        RefreshLocalizedTitles();
        NavigationView = CollectionViewSource.GetDefaultView(NavigationItems);
        NavigationView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItem.Group)));
        _dashboard = dashboard; _diagnostics = diagnostics; _monitoring = monitoring;
        _topology = topology; _tools = tools; _analytics = analytics; _timeline = timeline;
        _history = history; _reports = reports; _settings = settings; _about = about;
        _appDiagnostics = appDiagnostics; _trafficInspector = trafficInspector;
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

    /// <summary>Re-resolves every sidebar label + group header from the active string dictionary.</summary>
    public void RefreshLocalizedTitles()
    {
        foreach (var item in NavigationItems)
            item.DisplayTitle = LocalizationService.Get("Str.Nav." + item.Title.Replace(" ", ""), item.Title);
        GroupMonitoring = LocalizationService.Get("Str.Group.Monitoring", "MONITORING");
        GroupAnalysis = LocalizationService.Get("Str.Group.Analysis", "ANALYSIS");
        GroupSystem = LocalizationService.Get("Str.Group.System", "SYSTEM");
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
    private readonly TopologyViewModel _topology;
    private readonly ToolsViewModel _tools;
    private readonly AnalyticsViewModel _analytics;
    private readonly TimelineViewModel _timeline;
    private readonly HistoryViewModel _history;
    private readonly ReportsViewModel _reports;
    private readonly SettingsViewModel _settings;
    private readonly AboutViewModel _about;
    private readonly AppDiagnosticsViewModel _appDiagnostics;
    private readonly TrafficInspectorViewModel _trafficInspector;

    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    partial void OnSelectedNavIndexChanged(int value)
    {
        CurrentViewModel = value switch
        {
            1 => _diagnostics,
            2 => _monitoring,
            3 => _topology,
            4 => _tools,
            5 => _analytics,
            6 => _timeline,
            7 => _history,
            8 => _reports,
            9 => _settings,
            10 => _about,
            11 => _appDiagnostics,
            12 => _trafficInspector,
            _ => _dashboard
        };
        if (CurrentViewModel is AppDiagnosticsViewModel ad) ad.Refresh();
        if (CurrentViewModel is HistoryViewModel h) _ = h.RefreshAsync();
        if (CurrentViewModel is TimelineViewModel t) _ = t.RefreshAsync();
        if (CurrentViewModel is AnalyticsViewModel a) _ = a.RefreshAsync();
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
