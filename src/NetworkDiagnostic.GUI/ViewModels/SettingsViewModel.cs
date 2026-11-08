using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ISessionStore _sessions;
    private readonly ThemeService _theme;
    private readonly DialogService _dialogs;
    private readonly IUiNotifier _notifier;
    private readonly LocalDashboardService _dashboard;

    public SettingsViewModel(ISettingsService settings, ISessionStore sessions, ThemeService theme,
        DialogService dialogs, IUiNotifier notifier, LocalDashboardService dashboard)
    {
        _settings = settings; _sessions = sessions; _theme = theme; _dialogs = dialogs; _notifier = notifier;
        _dashboard = dashboard;
        LoadFromSettings();
    }

    [ObservableProperty] private string _selectedTheme = "Dark";
    [ObservableProperty] private int _pingCount;
    [ObservableProperty] private int _pingTimeoutMs;
    [ObservableProperty] private int _pingIntervalMs;
    [ObservableProperty] private int _traceMaxHops;
    [ObservableProperty] private int _dnsTimeoutMs;
    [ObservableProperty] private int _httpTimeoutMs;
    [ObservableProperty] private int _monitorIntervalSeconds;
    [ObservableProperty] private int _bandwidthMb;
    [ObservableProperty] private string _dnsResolversText = "";
    [ObservableProperty] private double _latencyWarningMs;
    [ObservableProperty] private double _lossWarningPercent;
    [ObservableProperty] private double _jitterWarningMs;
    [ObservableProperty] private int _certExpiryWarningDays;
    [ObservableProperty] private bool _enableDemoData;
    [ObservableProperty] private string _reportDirectory = "";
    [ObservableProperty] private int _purgeDays = 30;
    [ObservableProperty] private string _settingsPath = "";

    // v1.2.0 -------------------------------------------------------------
    [ObservableProperty] private bool _enableDnsCache;
    [ObservableProperty] private int _dnsCacheSeconds;
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _showAlertBalloons;
    [ObservableProperty] private bool _dashboardAutoStart;
    [ObservableProperty] private int _dashboardPort;
    [ObservableProperty] private string _dashboardStatus = "";
    [ObservableProperty] private bool _updateCheckEnabled;
    [ObservableProperty] private string _gitHubRepo = "";

    public ObservableCollection<string> ThemeOptions { get; } = ["Dark", "Light"];

    private void LoadFromSettings()
    {
        var s = _settings.Current;
        SelectedTheme = s.Theme; PingCount = s.PingCount; PingTimeoutMs = s.PingTimeoutMs; PingIntervalMs = s.PingIntervalMs;
        TraceMaxHops = s.TraceMaxHops; DnsTimeoutMs = s.DnsTimeoutMs; HttpTimeoutMs = s.HttpTimeoutMs;
        MonitorIntervalSeconds = s.MonitorIntervalSeconds; BandwidthMb = s.BandwidthMb;
        DnsResolversText = string.Join(", ", s.DnsResolvers);
        LatencyWarningMs = s.LatencyWarningMs; LossWarningPercent = s.LossWarningPercent; JitterWarningMs = s.JitterWarningMs;
        CertExpiryWarningDays = s.CertExpiryWarningDays; EnableDemoData = s.EnableDemoData;
        ReportDirectory = s.ReportDirectory; SettingsPath = _settings.SettingsFilePath;
        EnableDnsCache = s.EnableDnsCache; DnsCacheSeconds = s.DnsCacheSeconds;
        MinimizeToTray = s.MinimizeToTray; CloseToTray = s.CloseToTray; ShowAlertBalloons = s.ShowAlertBalloons;
        DashboardAutoStart = s.DashboardAutoStart; DashboardPort = s.DashboardPort;
        UpdateCheckEnabled = s.UpdateCheckEnabled; GitHubRepo = s.GitHubRepo;
        RefreshDashboardStatus();
    }

    private AppSettings BuildSettings() => new()
    {
        Theme = SelectedTheme, PingCount = PingCount, PingTimeoutMs = PingTimeoutMs, PingIntervalMs = PingIntervalMs,
        TraceMaxHops = TraceMaxHops, DnsTimeoutMs = DnsTimeoutMs, HttpTimeoutMs = HttpTimeoutMs,
        MonitorIntervalSeconds = MonitorIntervalSeconds, BandwidthMb = BandwidthMb,
        DnsResolvers = [.. DnsResolversText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        LatencyWarningMs = LatencyWarningMs, LossWarningPercent = LossWarningPercent,
        JitterWarningMs = JitterWarningMs, CertExpiryWarningDays = CertExpiryWarningDays,
        EnableDemoData = EnableDemoData, ReportDirectory = ReportDirectory,
        EnableDnsCache = EnableDnsCache, DnsCacheSeconds = Math.Clamp(DnsCacheSeconds, 5, 3600),
        MinimizeToTray = MinimizeToTray, CloseToTray = CloseToTray, ShowAlertBalloons = ShowAlertBalloons,
        DashboardAutoStart = DashboardAutoStart, DashboardPort = Math.Clamp(DashboardPort, 1024, 65535),
        UpdateCheckEnabled = UpdateCheckEnabled, GitHubRepo = GitHubRepo.Trim()
    };

    [RelayCommand]
    private void Save()
    {
        var result = _settings.Save(BuildSettings());
        if (!result.Valid) { _dialogs.Warning(result.Error, "Invalid settings"); return; }
        _theme.ApplyFromSettings();
        NetworkDiagnostic.Network.DnsService.CacheEnabled = EnableDnsCache;
        NetworkDiagnostic.Network.DnsService.CacheTtlSeconds = Math.Clamp(DnsCacheSeconds, 5, 3600);
        _notifier.ShowToast("Settings saved.", "Good");
        _notifier.SetStatus("Settings saved.");
    }

    [RelayCommand]
    private void Reset()
    {
        if (!_dialogs.Confirm("Restore all settings to their defaults?", "Reset settings")) return;
        var defaults = _settings.Reset();
        LoadFromSettings();
        _theme.ApplyFromSettings();
        _notifier.ShowToast("Settings restored to defaults.", "Informational");
    }

    [RelayCommand]
    private async Task BackupDatabaseAsync()
    {
        var path = _dialogs.PickSaveFile("SQLite database|*.db", $"backup_{DateTime.Now:yyyyMMdd_HHmmss}.db", "Backup database");
        if (path is null) return;
        try
        {
            await _sessions.BackupDatabaseAsync(path);
            _notifier.ShowToast($"Database backed up to {path}", "Good");
        }
        catch (Exception ex) { _dialogs.Error("Backup failed: " + ex.Message); }
    }

    [RelayCommand]
    private async Task PurgeOldAsync()
    {
        if (!_dialogs.Confirm($"Delete ALL sessions older than {PurgeDays} days?\nThis cannot be undone.", "Purge old history")) return;
        try
        {
            var removed = await _sessions.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-PurgeDays));
            _notifier.ShowToast($"{removed} session(s) removed.", removed > 0 ? "Good" : "Informational");
        }
        catch (Exception ex) { _dialogs.Error("Purge failed: " + ex.Message); }
    }

    [RelayCommand]
    private void PickReportFolder()
    {
        var folder = _dialogs.PickFolder("Select report output folder");
        if (folder is not null) ReportDirectory = folder;
    }

    // ---- v1.2.0: dashboard + update commands -------------------------------

    [RelayCommand]
    private void StartDashboard()
    {
        if (_dashboard.Start()) RefreshDashboardStatus();
    }

    [RelayCommand]
    private void StopDashboard()
    {
        _dashboard.Stop();
        RefreshDashboardStatus();
    }

    private void RefreshDashboardStatus() =>
        DashboardStatus = _dashboard.IsRunning
            ? $"Running at {_dashboard.Url} (open it in any browser)"
            : "Stopped. The dashboard is read-only and binds to 127.0.0.1 only.";

    [RelayCommand]
    private async Task CheckUpdateAsync()
    {
        var repo = string.IsNullOrWhiteSpace(GitHubRepo) ? _settings.Current.GitHubRepo : GitHubRepo.Trim();
        var current = typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        _notifier.SetStatus("Checking GitHub Releases for updates…");
        var info = await NetworkDiagnostic.Network.UpdateChecker.CheckAsync(repo, current);
        if (info is null)
            _notifier.ShowToast($"No release information found for '{repo}'. Set owner/repo in Settings.", "Informational");
        else if (info.IsNewer)
            _notifier.ShowToast($"Update available: version {info.LatestVersion} is on GitHub Releases.", "Good");
        else
            _notifier.ShowToast($"You are up to date (v{current}).", "Good");
    }
}
