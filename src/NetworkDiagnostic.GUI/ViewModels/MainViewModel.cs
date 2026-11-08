using System.Collections.ObjectModel;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.GUI.Controls;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public sealed record NavItem(string Title, string Glyph, int Index);

/// <summary>
/// Shell view model: sidebar navigation, status bar text, toast notifications.
/// Page views are created exactly ONCE and reused on every navigation — recreating them
/// per navigation used to re-subscribe their code-behind handlers to the singleton view
/// models on every visit, multiplying chart re-renders (and effectively freezing the UI
/// while a diagnostic run or live monitoring was active).
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ThemeService _theme;
    private readonly UiNotifier _notifier;

    public MainViewModel(ThemeService theme, UiNotifier notifier, DashboardViewModel dashboard, DiagnosticsViewModel diagnostics,
        MonitoringViewModel monitoring, TopologyViewModel topology, AnalyticsViewModel analytics,
        TimelineViewModel timeline, HistoryViewModel history, ReportsViewModel reports,
        SettingsViewModel settings, AboutViewModel about)
    {
        _theme = theme;
        _notifier = notifier;
        _notifier.StatusRequested += message => App.Current.Dispatcher.InvokeAsync(() => StatusText = message);
        _notifier.ToastRequested += (message, severity) => App.Current.Dispatcher.Invoke(() => ShowToastInternal(message, severity));
        NavigationItems =
        [
            new NavItem("Dashboard", "\uE80F", 0),
            new NavItem("Diagnostics", "\uE9F9", 1),
            new NavItem("Live Monitoring", "\uE7F4", 2),
            new NavItem("Topology", "\uF265", 3),
            new NavItem("Tools", "\uE90F", 4),
            new NavItem("Analytics", "\uE9D2", 5),
            new NavItem("Event Timeline", "\uE7C1", 6),
            new NavItem("History", "\uE81C", 7),
            new NavItem("Reports", "\uE8A5", 8),
            new NavItem("Settings", "\uE713", 9),
            new NavItem("About", "\uE946", 10)
        ];
        _dashboard = dashboard; _diagnostics = diagnostics; _monitoring = monitoring;
        _topology = topology; _analytics = analytics; _timeline = timeline;
        _history = history; _reports = reports; _settings = settings; _about = about;
        // Show the Dashboard immediately (the partial OnSelectedNavIndexChanged only fires on change).
        CurrentView = View<DashboardPage>(0);
    }

    public IReadOnlyList<NavItem> NavigationItems { get; }

    [ObservableProperty] private UserControl? _currentView;
    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private string _statusText = "Ready.";
    [ObservableProperty] private string _currentThemeName = "Dark";

    private readonly DashboardViewModel _dashboard;
    private readonly DiagnosticsViewModel _diagnostics;
    private readonly MonitoringViewModel _monitoring;
    private readonly TopologyViewModel _topology;
    private readonly AnalyticsViewModel _analytics;
    private readonly TimelineViewModel _timeline;
    private readonly HistoryViewModel _history;
    private readonly ReportsViewModel _reports;
    private readonly SettingsViewModel _settings;
    private readonly AboutViewModel _about;

    private readonly Dictionary<int, UserControl> _viewCache = [];

    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    partial void OnSelectedNavIndexChanged(int value)
    {
        CurrentView = value switch
        {
            1 => View<DiagnosticsPage>(1),
            2 => View<MonitoringPage>(2),
            3 => View<TopologyPage>(3),
            4 => View<ToolsPage>(4),
            5 => View<AnalyticsPage>(5),
            6 => View<TimelinePage>(6),
            7 => View<HistoryPage>(7),
            8 => View<ReportsPage>(8),
            9 => View<SettingsPage>(9),
            10 => View<AboutPage>(10),
            _ => View<DashboardPage>(0)
        };
        // One-shot refreshes when a page becomes visible. History is also refreshed after
        // a diagnostic run so the new session appears without a manual reload.
        if (CurrentViewModelOf(value) is HistoryViewModel h) _ = h.RefreshAsync();
        if (CurrentViewModelOf(value) is TimelineViewModel t) _ = t.RefreshAsync();
        if (CurrentViewModelOf(value) is AnalyticsViewModel a) _ = a.RefreshAsync();
        if (CurrentViewModelOf(value) is DashboardViewModel d) _ = d.RefreshAsync();
        if (CurrentViewModelOf(value) is ReportsViewModel r) _ = r.LoadSessionsAsync();
    }

    private static ObservableObject? CurrentViewModelOf(int index) => index switch
    {
        0 => App.GetService<DashboardViewModel>(),
        1 => App.GetService<DiagnosticsViewModel>(),
        2 => App.GetService<MonitoringViewModel>(),
        3 => App.GetService<TopologyViewModel>(),
        4 => App.GetService<ToolsViewModel>(),
        5 => App.GetService<AnalyticsViewModel>(),
        6 => App.GetService<TimelineViewModel>(),
        7 => App.GetService<HistoryViewModel>(),
        8 => App.GetService<ReportsViewModel>(),
        9 => App.GetService<SettingsViewModel>(),
        10 => App.GetService<AboutViewModel>(),
        _ => null
    };

    private UserControl View<T>(int index) where T : UserControl, new()
    {
        if (_viewCache.TryGetValue(index, out var cached)) return cached;
        var view = new T();
        _viewCache[index] = view;
        return view;
    }

    /// <summary>Shows the History page (used after a diagnostic run completes).</summary>
    public void NavigateTo(int index) => SelectedNavIndex = index;

    [RelayCommand]
    private void ToggleTheme()
    {
        _theme.Toggle();
        CurrentThemeName = _theme.CurrentTheme;
        StatusText = $"Switched to {_theme.CurrentTheme} theme.";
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
        App.Current.Dispatcher.Invoke(() =>
        {
            var main = App.GetService<MainViewModel>();
            if (main.Toasts.Contains(toast)) main.Toasts.Remove(toast);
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
