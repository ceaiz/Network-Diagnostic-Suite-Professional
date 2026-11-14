using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ISessionStore _sessions;
    private readonly DialogService _dialogs;
    private readonly IUiNotifier _notifier;

    public SettingsViewModel(ISettingsService settings, ISessionStore sessions,
        DialogService dialogs, IUiNotifier notifier)
    {
        _settings = settings; _sessions = sessions; _dialogs = dialogs; _notifier = notifier;
        LoadFromSettings();
    }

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
    [ObservableProperty] private bool _closeToTray = true;
    [ObservableProperty] private bool _dashboardEnabled = true;
    [ObservableProperty] private int _dashboardPort = 8787;
    [ObservableProperty] private bool _requireDashboardToken = true;
    [ObservableProperty] private string _dashboardLanguage = "en";
    public string[] DashboardLanguages { get; } = ["en", "fa"];
    [ObservableProperty] private bool _checkUpdatesOnStart = true;
    [ObservableProperty] private bool _notificationsEnabled;
    [ObservableProperty] private bool _telegramEnabled;
    [ObservableProperty] private string _telegramBotToken = "";
    [ObservableProperty] private string _telegramChatId = "";
    [ObservableProperty] private bool _smtpEnabled;
    [ObservableProperty] private string _smtpHost = "";
    [ObservableProperty] private int _smtpPort = 587;
    [ObservableProperty] private bool _smtpUseSsl = true;
    [ObservableProperty] private string _smtpUsername = "";
    [ObservableProperty] private string _smtpPassword = "";
    [ObservableProperty] private string _smtpFrom = "";
    [ObservableProperty] private string _smtpTo = "";
    [ObservableProperty] private string _internetProbeHost = "1.1.1.1";
    [ObservableProperty] private string _dnsProbeHost = "cloudflare.com";
    [ObservableProperty] private string _httpProbeUrl = "https://www.cloudflare.com";
    /// <summary>Selectable profile names for the combo box; the first entry is
    /// the empty "use global settings" choice. Rebuilt from <see cref="Profiles"/>
    /// whenever settings load or save.</summary>
    public ObservableCollection<string> ProfileNames { get; } = [""];
    [ObservableProperty] private string _activeMonitoringProfile = "";
    /// <summary>Editable monitoring profiles (v1.9.0): the Settings page now
    /// authors profile definitions directly instead of requiring a hand edit
    /// of settings.json.</summary>
    public ObservableCollection<ProfileEdit> Profiles { get; } = [];
    [ObservableProperty] private ProfileEdit? _selectedProfile;

    [RelayCommand]
    private void AddProfile()
    {
        var name = "Profile " + (Profiles.Count + 1);
        var taken = new HashSet<string>(Profiles.Select(p => p.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        var suffix = 2;
        var candidate = name;
        while (taken.Contains(candidate)) candidate = name + " (" + suffix++ + ")";
        var edit = new ProfileEdit { Name = candidate };
        Profiles.Add(edit);
        SelectedProfile = edit;
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (SelectedProfile is null) return;
        var removed = SelectedProfile;
        Profiles.Remove(removed);
        SelectedProfile = Profiles.Count > 0 ? Profiles[0] : null;
        if (string.Equals(ActiveMonitoringProfile, removed.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            ActiveMonitoringProfile = "";
    }
    [ObservableProperty] private bool _schedulingEnabled;
    [ObservableProperty] private string _schedulingRunKind = "Quick";
    [ObservableProperty] private string _schedulingTarget = "";
    [ObservableProperty] private int _schedulingEveryHours = 24;
    [ObservableProperty] private bool _schedulingExportReport = true;
    public string[] SchedulingRunKinds { get; } = ["Quick", "Full"];
    [ObservableProperty] private int _alertRepeatMinutes;
    [ObservableProperty] private bool _soundOnAlert;
    /// <summary>Editor for the first maintenance window (v1.9.0); additional
    /// windows authored in settings.json are preserved verbatim on save.</summary>
    [ObservableProperty] private string _maintenanceStart = "";
    [ObservableProperty] private string _maintenanceEnd = "";
    [ObservableProperty] private string _maintenanceDays = "";
    [ObservableProperty] private string _dashboardStatus = "";
    [ObservableProperty] private int _purgeDays = 30;
    [ObservableProperty] private string _settingsPath = "";

    private void LoadFromSettings()
    {
        var s = _settings.Current;
        PingCount = s.PingCount; PingTimeoutMs = s.PingTimeoutMs; PingIntervalMs = s.PingIntervalMs;
        TraceMaxHops = s.TraceMaxHops; DnsTimeoutMs = s.DnsTimeoutMs; HttpTimeoutMs = s.HttpTimeoutMs;
        MonitorIntervalSeconds = s.MonitorIntervalSeconds; BandwidthMb = s.BandwidthMb;
        DnsResolversText = string.Join(", ", s.DnsResolvers);
        LatencyWarningMs = s.LatencyWarningMs; LossWarningPercent = s.LossWarningPercent; JitterWarningMs = s.JitterWarningMs;
        CertExpiryWarningDays = s.CertExpiryWarningDays; EnableDemoData = s.EnableDemoData;
        ReportDirectory = s.ReportDirectory;
        CloseToTray = s.CloseToTray; DashboardEnabled = s.DashboardEnabled; DashboardPort = s.DashboardPort;
        RequireDashboardToken = s.RequireDashboardToken;
        DashboardLanguage = string.Equals(s.DashboardLanguage, "fa", StringComparison.OrdinalIgnoreCase) ? "fa" : "en";
        InternetProbeHost = s.InternetProbeHost; DnsProbeHost = s.DnsProbeHost; HttpProbeUrl = s.HttpProbeUrl;
        Profiles.Clear();
        foreach (var profile in s.MonitoringProfiles)
        {
            if (profile is null || string.IsNullOrWhiteSpace(profile.Name)) continue;
            Profiles.Add(new ProfileEdit
            {
                Name = profile.Name.Trim(),
                GatewayTarget = profile.GatewayTarget,
                InternetHost = profile.InternetHost,
                DnsName = profile.DnsName,
                HttpUrl = profile.HttpUrl,
                IntervalSeconds = profile.IntervalSeconds?.ToString() ?? "",
                LatencyWarningMs = profile.LatencyWarningMs?.ToString() ?? "",
                LossWarningPercent = profile.LossWarningPercent?.ToString() ?? "",
                JitterWarningMs = profile.JitterWarningMs?.ToString() ?? ""
            });
        }
        SelectedProfile = Profiles.Count > 0 ? Profiles[0] : null;
        RefreshProfileNames();
        ActiveMonitoringProfile = MonitoringProfiles.Find(s, s.ActiveMonitoringProfile)?.Name.Trim() ?? "";
        var sch = s.Scheduling ?? new SchedulingSettings();
        SchedulingEnabled = sch.Enabled;
        SchedulingRunKind = string.Equals(sch.RunKind, "Full", StringComparison.OrdinalIgnoreCase) ? "Full" : "Quick";
        SchedulingTarget = sch.Target; SchedulingEveryHours = sch.EveryHours;
        SchedulingExportReport = sch.ExportReport;
        CheckUpdatesOnStart = s.CheckUpdatesOnStart;
        AlertRepeatMinutes = s.AlertRepeatMinutes;
        var firstWindow = s.MaintenanceWindows is { Count: > 0 } ? s.MaintenanceWindows[0] : null;
        MaintenanceStart = firstWindow?.Start ?? "";
        MaintenanceEnd = firstWindow?.End ?? "";
        MaintenanceDays = firstWindow is null ? "" : string.Join(", ", firstWindow.Days);
        var n = s.Notifications ?? new NotificationSettings();
        SoundOnAlert = n.SoundOnAlert;
        NotificationsEnabled = n.Enabled; TelegramEnabled = n.TelegramEnabled;
        TelegramBotToken = n.TelegramBotToken; TelegramChatId = n.TelegramChatId;
        SmtpEnabled = n.SmtpEnabled; SmtpHost = n.SmtpHost; SmtpPort = n.SmtpPort;
        SmtpUseSsl = n.SmtpUseSsl; SmtpUsername = n.SmtpUsername; SmtpPassword = n.SmtpPassword;
        SmtpFrom = n.SmtpFrom; SmtpTo = n.SmtpTo;
        SettingsPath = _settings.SettingsFilePath;
        RefreshDashboardStatus();
    }

    private AppSettings BuildSettings() => new()
    {
        Theme = "Dark", PingCount = PingCount, PingTimeoutMs = PingTimeoutMs, PingIntervalMs = PingIntervalMs,
        TraceMaxHops = TraceMaxHops, DnsTimeoutMs = DnsTimeoutMs, HttpTimeoutMs = HttpTimeoutMs,
        MonitorIntervalSeconds = MonitorIntervalSeconds, BandwidthMb = BandwidthMb,
        DnsResolvers = [.. DnsResolversText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        LatencyWarningMs = LatencyWarningMs, LossWarningPercent = LossWarningPercent,
        JitterWarningMs = JitterWarningMs, CertExpiryWarningDays = CertExpiryWarningDays,
        EnableDemoData = EnableDemoData, ReportDirectory = ReportDirectory,
        CloseToTray = CloseToTray, DashboardEnabled = DashboardEnabled,
        DashboardPort = DashboardPort, RequireDashboardToken = RequireDashboardToken,
        DashboardLanguage = DashboardLanguage,
        CheckUpdatesOnStart = CheckUpdatesOnStart,
        InternetProbeHost = InternetProbeHost, DnsProbeHost = DnsProbeHost, HttpProbeUrl = HttpProbeUrl,
        // Profiles are authored in the editor above (v1.9.0). Blank-named rows
        // are dropped and duplicate names keep the first definition, matching
        // the resolver's case-insensitive first-match behaviour.
        MonitoringProfiles = BuildProfiles(),
        ActiveMonitoringProfile = ActiveMonitoringProfile,
        Scheduling = new SchedulingSettings
        {
            Enabled = SchedulingEnabled, RunKind = SchedulingRunKind, Target = SchedulingTarget,
            EveryHours = SchedulingEveryHours, ExportReport = SchedulingExportReport,
            // Runtime state owned by the scheduler service — preserve it verbatim.
            LastRunUtc = _settings.Current.Scheduling?.LastRunUtc
        },
        AlertRepeatMinutes = AlertRepeatMinutes,
        MaintenanceWindows = BuildMaintenanceWindows(),
        Notifications = new NotificationSettings
        {
            Enabled = NotificationsEnabled, SoundOnAlert = SoundOnAlert, TelegramEnabled = TelegramEnabled,
            TelegramBotToken = TelegramBotToken, TelegramChatId = TelegramChatId,
            SmtpEnabled = SmtpEnabled, SmtpHost = SmtpHost, SmtpPort = SmtpPort,
            SmtpUseSsl = SmtpUseSsl, SmtpUsername = SmtpUsername, SmtpPassword = SmtpPassword,
            SmtpFrom = SmtpFrom, SmtpTo = SmtpTo
        }
    };

    private List<MaintenanceWindow> BuildMaintenanceWindows()
    {
        var windows = new List<MaintenanceWindow>();
        if (!string.IsNullOrWhiteSpace(MaintenanceStart) && !string.IsNullOrWhiteSpace(MaintenanceEnd))
        {
            windows.Add(new MaintenanceWindow
            {
                Start = MaintenanceStart.Trim(),
                End = MaintenanceEnd.Trim(),
                Days = [.. MaintenanceDays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
            });
        }
        // Windows beyond the first are not edited here; keep them as loaded.
        var existing = _settings.Current.MaintenanceWindows;
        if (existing is { Count: > 1 })
            windows.AddRange(existing.Skip(1).Where(w => w is not null));
        return windows;
    }

    private List<MonitoringProfile> BuildProfiles()
    {
        var result = new List<MonitoringProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var edit in Profiles)
        {
            var name = edit.Name.Trim();
            if (name.Length == 0 || !seen.Add(name)) continue;
            result.Add(new MonitoringProfile
            {
                Name = name,
                GatewayTarget = edit.GatewayTarget.Trim(),
                InternetHost = edit.InternetHost.Trim(),
                DnsName = edit.DnsName.Trim(),
                HttpUrl = edit.HttpUrl.Trim(),
                IntervalSeconds = int.TryParse(edit.IntervalSeconds.Trim(), out var interval) ? interval : null,
                LatencyWarningMs = double.TryParse(edit.LatencyWarningMs.Trim(), out var latency) ? latency : null,
                LossWarningPercent = double.TryParse(edit.LossWarningPercent.Trim(), out var loss) ? loss : null,
                JitterWarningMs = double.TryParse(edit.JitterWarningMs.Trim(), out var jitter) ? jitter : null
            });
        }
        return result;
    }

    private void RefreshProfileNames()
    {
        ProfileNames.Clear();
        ProfileNames.Add("");
        foreach (var edit in Profiles)
            if (!string.IsNullOrWhiteSpace(edit.Name))
                ProfileNames.Add(edit.Name.Trim());
    }

    [RelayCommand]
    private void Save()
    {
        var result = _settings.Save(BuildSettings());
        if (!result.Valid) { _dialogs.Warning(result.Error, "Invalid settings"); return; }
        RefreshProfileNames();
        var dashboard = App.GetService<WebDashboardService>();
        _ = dashboard.StopAsync();
        if (DashboardEnabled) _ = dashboard.StartAsync();
        RefreshDashboardStatus();
        _notifier.ShowToast("Settings saved.", "Good");
        _notifier.SetStatus("Settings saved.");
    }

    [RelayCommand]
    private void Reset()
    {
        if (!_dialogs.Confirm("Restore all settings to their defaults?", "Reset settings")) return;
        var defaults = _settings.Reset();
        LoadFromSettings();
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

    /// <summary>Sends a test notification through the enabled channels using the
    /// values currently on screen (no need to save first). The service itself
    /// never throws; this guard covers service resolution and the toast path.</summary>
    [RelayCommand]
    private async Task SendTestNotificationAsync()
    {
        try
        {
            var notifications = App.GetService<INotificationService>();
            var result = await notifications.SendTestAsync(BuildSettings().Notifications);
            if (result.Success)
            {
                _notifier.ShowToast($"Test notification sent via {string.Join(", ", result.ChannelsAttempted)}.", "Good");
                _notifier.SetStatus("Test notification sent.");
            }
            else
            {
                var detail = result.Errors.Count > 0
                    ? string.Join(" ", result.Errors)
                    : "No notification channel is enabled and configured.";
                _notifier.ShowToast("Test notification failed: " + detail, "Warning");
                _notifier.SetStatus("Test notification failed.");
            }
        }
        catch (Exception ex)
        {
            _dialogs.Error("Test notification failed: " + ex.Message);
        }
    }

    [RelayCommand]
    private void PickReportFolder()
    {
        var folder = _dialogs.PickFolder("Select report output folder");
        if (folder is not null) ReportDirectory = folder;
    }

    private void RefreshDashboardStatus()
    {
        var dashboard = App.GetService<WebDashboardService>();
        DashboardStatus = dashboard.IsRunning ? $"Running at {dashboard.Url}" : "Stopped.";
    }

    [RelayCommand]
    private async Task ToggleDashboardAsync()
    {
        var dashboard = App.GetService<WebDashboardService>();
        if (dashboard.IsRunning) await dashboard.StopAsync();
        else await dashboard.StartAsync();
        RefreshDashboardStatus();
    }

    [RelayCommand]
    private void OpenDashboard()
    {
        var dashboard = App.GetService<WebDashboardService>();
        if (!dashboard.IsRunning) _ = dashboard.StartAsync();
        WebDashboardService.OpenInBrowser(dashboard.BrowserUrl);
    }

    [RelayCommand]
    private void OpenExportsFolder()
    {
        var root = OutputPaths.ExportsRoot(ReportDirectory);
        System.IO.Directory.CreateDirectory(root);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(root) { UseShellExecute = true });
        }
        catch (Exception ex) { _dialogs.Warning("Could not open the folder: " + ex.Message); }
    }
}

/// <summary>One editable monitoring profile row (v1.9.0). Numeric overrides
/// are kept as text so a blank field naturally means "no override"; they are
/// parsed when settings are built, and unparseable text is treated as unset —
/// the resolver then falls back to the global values.</summary>
public partial class ProfileEdit : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _gatewayTarget = "";
    [ObservableProperty] private string _internetHost = "";
    [ObservableProperty] private string _dnsName = "";
    [ObservableProperty] private string _httpUrl = "";
    [ObservableProperty] private string _intervalSeconds = "";
    [ObservableProperty] private string _latencyWarningMs = "";
    [ObservableProperty] private string _lossWarningPercent = "";
    [ObservableProperty] private string _jitterWarningMs = "";
}

