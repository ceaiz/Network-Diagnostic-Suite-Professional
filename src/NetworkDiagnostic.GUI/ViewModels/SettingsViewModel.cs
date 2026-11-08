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

    public SettingsViewModel(ISettingsService settings, ISessionStore sessions, ThemeService theme,
        DialogService dialogs, IUiNotifier notifier)
    {
        _settings = settings; _sessions = sessions; _theme = theme; _dialogs = dialogs; _notifier = notifier;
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

    // v1.3.0 options
    [ObservableProperty] private bool _showTrayIcon;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _backgroundMonitoring;
    [ObservableProperty] private bool _notifyOnQualityDrop;
    [ObservableProperty] private bool _webDashboardEnabled;
    [ObservableProperty] private int _webDashboardPort;
    [ObservableProperty] private string _updateRepository = "";
    [ObservableProperty] private bool _dnsCacheEnabled;
    [ObservableProperty] private bool _parallelDiagnostics;
    [ObservableProperty] private string _appVersion = UpdateService.CurrentVersion;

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
        ShowTrayIcon = s.ShowTrayIcon; CloseToTray = s.CloseToTray; BackgroundMonitoring = s.BackgroundMonitoring;
        NotifyOnQualityDrop = s.NotifyOnQualityDrop;
        WebDashboardEnabled = s.WebDashboardEnabled; WebDashboardPort = s.WebDashboardPort;
        UpdateRepository = s.UpdateRepository; DnsCacheEnabled = s.DnsCacheEnabled;
        ParallelDiagnostics = s.ParallelDiagnostics;
    }

    private AppSettings BuildSettings()
    {
        // Base on the CURRENT settings so properties not shown on this page (scoring weights)
        // are preserved instead of silently reset to defaults on every save.
        var current = _settings.Current;
        return new AppSettings
        {
            Theme = SelectedTheme, PingCount = PingCount, PingTimeoutMs = PingTimeoutMs, PingIntervalMs = PingIntervalMs,
            TraceMaxHops = TraceMaxHops, DnsTimeoutMs = DnsTimeoutMs, HttpTimeoutMs = HttpTimeoutMs,
            MonitorIntervalSeconds = MonitorIntervalSeconds, BandwidthMb = BandwidthMb,
            DnsResolvers = [.. DnsResolversText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            LatencyWarningMs = LatencyWarningMs, LossWarningPercent = LossWarningPercent,
            JitterWarningMs = JitterWarningMs, CertExpiryWarningDays = CertExpiryWarningDays,
            EnableDemoData = EnableDemoData, ReportDirectory = ReportDirectory,
            WeightLatency = current.WeightLatency, WeightPacketLoss = current.WeightPacketLoss,
            WeightJitter = current.WeightJitter, WeightStability = current.WeightStability,
            WeightDns = current.WeightDns, WeightConnectivity = current.WeightConnectivity,
            MaxChartPoints = current.MaxChartPoints,
            ShowTrayIcon = ShowTrayIcon, CloseToTray = CloseToTray, BackgroundMonitoring = BackgroundMonitoring,
            NotifyOnQualityDrop = NotifyOnQualityDrop,
            WebDashboardEnabled = WebDashboardEnabled, WebDashboardPort = WebDashboardPort,
            UpdateRepository = UpdateRepository.Trim(), DnsCacheEnabled = DnsCacheEnabled,
            ParallelDiagnostics = ParallelDiagnostics
        };
    }

    [RelayCommand]
    private void Save()
    {
        var result = _settings.Save(BuildSettings());
        if (!result.Valid) { _dialogs.Warning(result.Error, "Invalid settings"); return; }
        _theme.ApplyFromSettings();
        SettingsApplied?.Invoke(this, _settings.Current);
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

    /// <summary>Applied after save: tray visibility and dashboard start/stop are runtime services.</summary>
    public event EventHandler<AppSettings>? SettingsApplied;
}
