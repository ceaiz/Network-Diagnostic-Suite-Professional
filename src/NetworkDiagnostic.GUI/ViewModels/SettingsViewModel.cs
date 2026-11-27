using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Infrastructure.Settings;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ISessionStore _sessions;
    private readonly IUiNotifier _notifier;
    private readonly INotificationService _notifications;
    private readonly AppDiagnosticsLog? _diagnostics;

    public SettingsViewModel(ISettingsService settings, ISessionStore sessions,
        IUiNotifier notifier,
        INotificationService notifications,
        AppDiagnosticsLog? diagnostics = null)
    {
        _settings = settings; _sessions = sessions; _notifier = notifier;
        _notifications = notifications;
        _diagnostics = diagnostics;
        // v2.2.0: the last real/test notification attempt is shown in the
        // notifications section and kept live as attempts complete.
        _notifications.AttemptCompleted += (_, _) => _ = App.Current.Dispatcher.InvokeAsync(RefreshNotificationStatus);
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
    /// <summary>HTTPS toggle for the web dashboard (v2.2.0, B1).</summary>
    [ObservableProperty] private bool _dashboardUseHttps;
    /// <summary>Periodic new-device watch toggle (v2.2.0, B1).</summary>
    [ObservableProperty] private bool _deviceWatchEnabled;
    /// <summary>Save outcome shown on the page itself (v2.2.0): validation blocks
    /// (e.g. an invalid TCP target port) and dropped-row notes land here, not
    /// only in a transient toast.</summary>
    [ObservableProperty] private string _saveStatusText = "";
    [ObservableProperty] private int _dashboardPort = 8787;
    [ObservableProperty] private bool _requireDashboardToken = true;
    [ObservableProperty] private bool _dashboardAllowLan;
    /// <summary>Last notification attempt summary (v2.2.0, A2), from
    /// INotificationService.LastAttempt; refreshed on load and on AttemptCompleted.</summary>
    [ObservableProperty] private string _lastNotificationAttemptText = "";
    [ObservableProperty] private bool _floatingWidgetEnabled;
    [ObservableProperty] private string _dashboardShareUrl = "";
    [ObservableProperty] private string _dashboardLanUrl = "";
    [ObservableProperty] private string _dashboardLanguage = "en";
    public string[] DashboardLanguages { get; } = ["en", "fa"];
    [ObservableProperty] private bool _checkUpdatesOnStart = true;
    [ObservableProperty] private bool _notificationsEnabled;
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

    // ---- Settings profiles (v2.7.0, Phase 2 §2.5) -------------------------
    // Named snapshots of the ENTIRE settings object (SettingsProfile /
    // SettingsProfileManager in Core) — distinct from the monitoring
    // profiles above, which only override probe targets. All operations go
    // through ISettingsService.Save, so a switch raises SettingsChanged and
    // the live multi-target session is re-applied by MonitoringViewModel's
    // existing subscription (ApplySettingsAsync + RetainTargets inside
    // MultiTargetMonitor) — there is deliberately no second apply path
    // here, and ApplySettingsAsync replaces the monitor's loop instead of
    // adding one, so switching cannot duplicate monitoring tasks/handlers.

    /// <summary>Names of the stored settings profiles, for the list box.</summary>
    public ObservableCollection<string> SettingsProfileNames { get; } = [];
    [ObservableProperty] private string? _selectedSettingsProfileName;
    /// <summary>Name box: the new profile's name for Create, the new name for Rename.</summary>
    [ObservableProperty] private string _settingsProfileNameInput = "";
    /// <summary>"Active profile: X" line (X = the localized "Default" when none is active).</summary>
    [ObservableProperty] private string _activeSettingsProfileText = "";
    /// <summary>Outcome of the last profile operation, shown in the section.</summary>
    [ObservableProperty] private string _settingsProfileStatus = "";

    private void RefreshSettingsProfiles()
    {
        var current = _settings.Current;
        SettingsProfileNames.Clear();
        foreach (var profile in current.SettingsProfiles ?? [])
            if (profile is not null && !string.IsNullOrWhiteSpace(profile.Name))
                SettingsProfileNames.Add(profile.Name.Trim());
        if (SelectedSettingsProfileName is not null
            && !SettingsProfileNames.Contains(SelectedSettingsProfileName))
            SelectedSettingsProfileName = null;
        var active = current.ActiveSettingsProfileName?.Trim();
        ActiveSettingsProfileText = string.Format(CultureInfo.CurrentCulture,
            LocalizationService.Get("Str.Vm.Settings.ProfileActive", "Active profile: {0}"),
            string.IsNullOrEmpty(active)
                ? LocalizationService.Get("Str.Health.Profile.Default", "Default")
                : active);
    }

    private void SetProfileStatus(string key, string fallback, params object[] args)
    {
        SettingsProfileStatus = string.Format(CultureInfo.CurrentCulture,
            LocalizationService.Get(key, fallback), args);
        _notifier.SetStatus(SettingsProfileStatus);
    }

    /// <summary>Persists a profile-operation result through the one save
    /// path and resyncs the page. Returns false (with the reason shown)
    /// when the settings service rejects the save.</summary>
    private bool SaveProfileChange(AppSettings next)
    {
        var result = _settings.Save(next);
        if (!result.Valid)
        {
            SettingsProfileStatus = result.Error;
            return false;
        }
        LoadFromSettings();
        return true;
    }

    [RelayCommand]
    private void CreateSettingsProfile()
    {
        // The snapshot captures the settings AS SHOWN on this page
        // (BuildSettings), registered alongside the stored profiles.
        var basis = BuildSettings();
        var error = SettingsProfileManager.ValidateName(basis, SettingsProfileNameInput);
        if (error == SettingsProfileNameError.Empty)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileNameRequired", "Enter a name for the new profile first.");
            return;
        }
        if (error == SettingsProfileNameError.Duplicate)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileDuplicate", "A profile named '{0}' already exists.", SettingsProfileNameInput.Trim());
            return;
        }
        if (!SaveProfileChange(SettingsProfileManager.Create(basis, SettingsProfileNameInput))) return;
        SelectedSettingsProfileName = SettingsProfileNameInput.Trim();
        SetProfileStatus("Str.Vm.Settings.ProfileCreated", "Profile '{0}' created from the current settings.", SettingsProfileNameInput.Trim());
        SettingsProfileNameInput = "";
    }

    [RelayCommand]
    private void RenameSettingsProfile()
    {
        if (SelectedSettingsProfileName is null)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileSelectFirst", "Select a profile in the list first.");
            return;
        }
        var error = SettingsProfileManager.ValidateName(_settings.Current, SettingsProfileNameInput,
            excludingName: SelectedSettingsProfileName);
        if (error == SettingsProfileNameError.Empty)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileNameRequired", "Enter a name for the new profile first.");
            return;
        }
        if (error == SettingsProfileNameError.Duplicate)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileDuplicate", "A profile named '{0}' already exists.", SettingsProfileNameInput.Trim());
            return;
        }
        var next = SettingsProfileManager.Rename(_settings.Current, SelectedSettingsProfileName, SettingsProfileNameInput);
        if (next is null)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileNotFound", "Profile '{0}' no longer exists.", SelectedSettingsProfileName);
            return;
        }
        if (!SaveProfileChange(next)) return;
        SelectedSettingsProfileName = SettingsProfileNameInput.Trim();
        SetProfileStatus("Str.Vm.Settings.ProfileRenamed", "Profile renamed to '{0}'.", SettingsProfileNameInput.Trim());
        SettingsProfileNameInput = "";
    }

    [RelayCommand]
    private void DeleteSettingsProfile()
    {
        if (SelectedSettingsProfileName is null)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileSelectFirst", "Select a profile in the list first.");
            return;
        }
        var wasActive = string.Equals(_settings.Current.ActiveSettingsProfileName?.Trim(),
            SelectedSettingsProfileName, StringComparison.OrdinalIgnoreCase);
        var next = SettingsProfileManager.Delete(_settings.Current, SelectedSettingsProfileName);
        if (next is null)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileNotFound", "Profile '{0}' no longer exists.", SelectedSettingsProfileName);
            return;
        }
        var removedName = SelectedSettingsProfileName;
        if (!SaveProfileChange(next)) return;
        // Deleting the active profile removes only its snapshot: the live
        // values stay as they are and the active marker falls back to
        // Default (SettingsProfileManager.Delete) — say so when it happens.
        if (wasActive)
            SetProfileStatus("Str.Vm.Settings.ProfileDeletedActive",
                "Profile '{0}' deleted. It was the active profile, so the active profile is now Default; your current settings were not changed.", removedName);
        else
            SetProfileStatus("Str.Vm.Settings.ProfileDeleted", "Profile '{0}' deleted.", removedName);
        App.GetService<MainViewModel>().RefreshNetworkHealth();
    }

    [RelayCommand]
    private void SwitchSettingsProfile()
    {
        if (SelectedSettingsProfileName is null)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileSelectFirst", "Select a profile in the list first.");
            return;
        }
        var next = SettingsProfileManager.BuildSwitch(_settings.Current, SelectedSettingsProfileName);
        if (next is null)
        {
            SetProfileStatus("Str.Vm.Settings.ProfileNotFound", "Profile '{0}' no longer exists.", SelectedSettingsProfileName);
            return;
        }
        // THE apply path (§2.5): Save raises SettingsChanged, which drives
        // the exact live-apply a normal Settings save gets — the running
        // multi-target session is reconfigured via
        // MultiTargetMonitor.ApplySettingsAsync (which retains tracker
        // state via TargetStatusTracker.RetainTargets). Nothing else to
        // call here; theme/language follow like SaveAsync applies them.
        if (!SaveProfileChange(next)) return;
        try
        {
            App.GetService<ThemeService>().ApplyTheme(next.Theme);
            App.GetService<LocalizationService>().Apply(next.GuiLanguage);
        }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                $"Theme/language apply after profile switch failed: {ex.GetType().Name}: {ex.Message}");
        }
        App.GetService<MainViewModel>().RefreshNetworkHealth();
        SetProfileStatus("Str.Vm.Settings.ProfileSwitched", "Switched to profile '{0}'.", next.ActiveSettingsProfileName);
    }
    [ObservableProperty] private bool _schedulingEnabled;
    [ObservableProperty] private string _schedulingRunKind = "Quick";
    [ObservableProperty] private string _schedulingTarget = "";
    [ObservableProperty] private int _schedulingEveryHours = 24;
    [ObservableProperty] private bool _schedulingExportReport = true;
    [ObservableProperty] private bool _schedulingUseTaskScheduler;
    public string[] SchedulingRunKinds { get; } = ["Quick", "Full"];
    [ObservableProperty] private int _alertRepeatMinutes;
    [ObservableProperty] private bool _soundOnAlert;
    /// <summary>Desktop (tray balloon) notifications for important alerts
    /// (v2.6.0, Phase 3 item 5); default ON in NotificationSettings.</summary>
    [ObservableProperty] private bool _desktopNotificationsEnabled = true;
    /// <summary>Editor for the first maintenance window (v1.9.0); additional
    /// windows authored in settings.json are preserved verbatim on save.</summary>
    [ObservableProperty] private string _maintenanceStart = "";
    [ObservableProperty] private string _maintenanceEnd = "";
    [ObservableProperty] private string _maintenanceDays = "";
    [ObservableProperty] private int _historyRetentionDays;
    [ObservableProperty] private bool _weeklyReportEnabled;
    [ObservableProperty] private string _weeklyReportDay = "Monday";
    [ObservableProperty] private string _weeklyReportTime = "08:00";
    [ObservableProperty] private string _weeklyReportOutputFolder = "";
    public string[] WeekDays { get; } = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
    [ObservableProperty] private string _dashboardStatus = "";

    /// <summary>Low-resource mode (v2.7.0, Phase 2): slows UI refresh
    /// cadence only — see AppSettings.LowResourceMode for the exact
    /// behaviour. Applied live on save via ISettingsService.SettingsChanged.</summary>
    [ObservableProperty] private bool _lowResourceMode;

    // ---- v2.0.0 settings ----
    [ObservableProperty] private string _theme = "Dark";
    public string[] ThemeOptions { get; } = ["Dark", "Light"];
    [ObservableProperty] private string _guiLanguage = "en";
    public string[] GuiLanguages { get; } = ["en", "fa"];
    [ObservableProperty] private string _geoIpEndpoint = "";
    [ObservableProperty] private bool _dashboardAutoRefresh = true;
    [ObservableProperty] private bool _multiTargetEnabled;
    [ObservableProperty] private int _multiTargetIntervalSeconds = 15;
    [ObservableProperty] private string _mutedTargetGroupsText = "";
    /// <summary>Editable multi-target monitoring rows (v2.0.0).</summary>
    public ObservableCollection<MonitorTargetEdit> MonitorTargetEdits { get; } = [];
    [ObservableProperty] private MonitorTargetEdit? _selectedMonitorTarget;
    [RelayCommand] private void AddMonitorTarget()
    {
        var row = new MonitorTargetEdit { Name = "Target " + (MonitorTargetEdits.Count + 1) };
        MonitorTargetEdits.Add(row);
        SelectedMonitorTarget = row;
    }
    [RelayCommand] private void RemoveMonitorTarget()
    {
        if (SelectedMonitorTarget is not null) MonitorTargetEdits.Remove(SelectedMonitorTarget);
    }
    [ObservableProperty] private bool _discoveryAlertOnNewDevice = true;
    [ObservableProperty] private string _discoverySubnetOverride = "";
    [ObservableProperty] private int _discoveryScanTimeoutMs = 400;
    /// <summary>Device-watch scan interval in seconds (v2.2.0).</summary>
    [ObservableProperty] private int _discoveryWatchIntervalSeconds = 300;
    [ObservableProperty] private string _speedTestDownloadUrl = "";
    [ObservableProperty] private string _speedTestUploadUrl = "";
    [ObservableProperty] private int _speedTestDownloadBytes = 25_000_000;
    [ObservableProperty] private bool _speedTestScheduledEnabled;
    [ObservableProperty] private int _speedTestScheduledIntervalHours;
    /// <summary>ISP quality-drop baseline alerts (v2.2.0, B4).</summary>
    [ObservableProperty] private bool _speedTestBaselineAlertEnabled;
    [ObservableProperty] private double _speedTestBaselineDropThresholdPercent = 30;
    /// <summary>Editable SNMP device rows (v2.0.0). Community is edited via a PasswordBox in the page.</summary>
    public ObservableCollection<SnmpDeviceEdit> SnmpDeviceEdits { get; } = [];
    [ObservableProperty] private SnmpDeviceEdit? _selectedSnmpDevice;
    [RelayCommand] private void AddSnmpDevice()
    {
        var row = new SnmpDeviceEdit { Name = "Device " + (SnmpDeviceEdits.Count + 1), Community = "public" };
        SnmpDeviceEdits.Add(row);
        SelectedSnmpDevice = row;
    }
    [RelayCommand] private void RemoveSnmpDevice()
    {
        if (SelectedSnmpDevice is not null) SnmpDeviceEdits.Remove(SelectedSnmpDevice);
    }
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
        DashboardUseHttps = s.DashboardUseHttps;
        DeviceWatchEnabled = s.DeviceWatchEnabled;
        RequireDashboardToken = s.RequireDashboardToken;
        DashboardAllowLan = s.DashboardAllowLan;
        FloatingWidgetEnabled = s.FloatingWidgetEnabled;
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
                IntervalSeconds = profile.IntervalSeconds?.ToString(CultureInfo.CurrentCulture) ?? "",
                LatencyWarningMs = profile.LatencyWarningMs?.ToString(CultureInfo.CurrentCulture) ?? "",
                LossWarningPercent = profile.LossWarningPercent?.ToString(CultureInfo.CurrentCulture) ?? "",
                JitterWarningMs = profile.JitterWarningMs?.ToString(CultureInfo.CurrentCulture) ?? ""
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
        SchedulingUseTaskScheduler = sch.UseTaskScheduler;
        CheckUpdatesOnStart = s.CheckUpdatesOnStart;
        AlertRepeatMinutes = s.AlertRepeatMinutes;
        HistoryRetentionDays = s.HistoryRetentionDays;
        var wr = s.WeeklyReport ?? new WeeklyReportSettings();
        WeeklyReportEnabled = wr.Enabled;
        WeeklyReportDay = WeekDays.Contains(wr.Day) ? wr.Day : "Monday";
        WeeklyReportTime = wr.Time;
        WeeklyReportOutputFolder = wr.OutputFolder ?? "";
        var firstWindow = s.MaintenanceWindows is { Count: > 0 } ? s.MaintenanceWindows[0] : null;
        MaintenanceStart = firstWindow?.Start ?? "";
        MaintenanceEnd = firstWindow?.End ?? "";
        MaintenanceDays = firstWindow is null ? "" : string.Join(", ", firstWindow.Days);
        var n = s.Notifications ?? new NotificationSettings();
        SoundOnAlert = n.SoundOnAlert;
        DesktopNotificationsEnabled = n.DesktopNotificationsEnabled;
        NotificationsEnabled = n.Enabled;
        Theme = string.Equals(s.Theme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        LowResourceMode = s.LowResourceMode;
        GuiLanguage = string.Equals(s.GuiLanguage, "fa", StringComparison.OrdinalIgnoreCase) ? "fa" : "en";
        GeoIpEndpoint = s.GeoIpEndpoint ?? "";
        DashboardAutoRefresh = s.DashboardAutoRefresh;
        MultiTargetEnabled = s.MultiTargetEnabled;
        MultiTargetIntervalSeconds = s.MultiTargetIntervalSeconds;
        MutedTargetGroupsText = string.Join(", ", s.MutedTargetGroups ?? []);
        MonitorTargetEdits.Clear();
        foreach (var target in s.MonitorTargets ?? [])
        {
            if (target is null) continue;
            MonitorTargetEdits.Add(new MonitorTargetEdit
            {
                Name = target.Name, Host = target.Host, Group = target.Group,
                Kind = target.Kind.ToString(), HttpUrl = target.HttpUrl, Port = target.Port,
                AlertsEnabled = target.AlertsEnabled
            });
        }
        SelectedMonitorTarget = MonitorTargetEdits.Count > 0 ? MonitorTargetEdits[0] : null;
        var disc = s.Discovery ?? new DiscoverySettings();
        DiscoveryAlertOnNewDevice = disc.AlertOnNewDevice;
        DiscoverySubnetOverride = disc.SubnetOverride;
        DiscoveryScanTimeoutMs = disc.ScanTimeoutMs;
        DiscoveryWatchIntervalSeconds = disc.WatchIntervalSeconds;
        var st = s.SpeedTest ?? new SpeedTestSettings();
        SpeedTestDownloadUrl = st.DownloadUrl; SpeedTestUploadUrl = st.UploadUrl;
        SpeedTestDownloadBytes = st.DownloadBytes;
        SpeedTestScheduledEnabled = st.ScheduledEnabled;
        SpeedTestScheduledIntervalHours = st.ScheduledIntervalHours;
        SpeedTestBaselineAlertEnabled = st.BaselineAlertEnabled;
        SpeedTestBaselineDropThresholdPercent = st.BaselineDropThresholdPercent;
        SnmpDeviceEdits.Clear();
        foreach (var device in s.SnmpDevices ?? [])
        {
            if (device is null) continue;
            SnmpDeviceEdits.Add(new SnmpDeviceEdit
            {
                Name = device.Name, Host = device.Host, Port = device.Port, Community = device.Community,
                Version = device.Version.ToString(), SecurityName = device.SecurityName,
                AuthProtocol = device.AuthProtocol.ToString(), AuthPassword = device.AuthPassword,
                PrivProtocol = device.PrivProtocol.ToString(), PrivPassword = device.PrivPassword
            });
        }
        SelectedSnmpDevice = SnmpDeviceEdits.Count > 0 ? SnmpDeviceEdits[0] : null;
        RefreshSettingsProfiles();
        SettingsPath = _settings.SettingsFilePath;
        RefreshDashboardStatus();
        RefreshNotificationStatus();
    }

    /// <summary>Rebuilds the "last notification attempt" line (v2.2.0) from the
    /// notification service's recorded attempt, distinguishing a master-switch
    /// block from a no-channel block from a real send result.</summary>
    private void RefreshNotificationStatus()
    {
        var attempt = _notifications.LastAttempt;
        if (attempt is null)
        {
            LastNotificationAttemptText = LocalizationService.Get("Str.Vm.Settings.NoAttemptYet",
                "No notification attempt recorded yet.");
            return;
        }
        string detail;
        if (attempt.Result.Success)
            detail = string.Join(", ", attempt.Result.ChannelsAttempted);
        else if (attempt.Result.Equals(NotificationResult.MasterSwitchOff))
            detail = "blocked — the master notifications switch is off";
        else if (attempt.Result.Errors.Count > 0)
            detail = string.Join(" ", attempt.Result.Errors);
        else
            detail = LocalizationService.Get("Str.Vm.Settings.NoChannel",
                "No notification channel is enabled and configured.");
        LastNotificationAttemptText = string.Format(CultureInfo.CurrentCulture, 
            LocalizationService.Get("Str.Vm.Settings.LastAttempt", "Last notification attempt: {0} ({1}) — {2}"),
            attempt.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
            attempt.IsTest
                ? LocalizationService.Get("Str.Vm.Settings.AttemptTest", "test")
                : LocalizationService.Get("Str.Vm.Settings.AttemptReal", "real alert"),
            detail);
    }

    private AppSettings BuildSettings() => new()
    {
        Theme = Theme, PingCount = PingCount, PingTimeoutMs = PingTimeoutMs, PingIntervalMs = PingIntervalMs,
        TraceMaxHops = TraceMaxHops, DnsTimeoutMs = DnsTimeoutMs, HttpTimeoutMs = HttpTimeoutMs,
        MonitorIntervalSeconds = MonitorIntervalSeconds, BandwidthMb = BandwidthMb,
        DnsResolvers = [.. DnsResolversText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        LatencyWarningMs = LatencyWarningMs, LossWarningPercent = LossWarningPercent,
        JitterWarningMs = JitterWarningMs, CertExpiryWarningDays = CertExpiryWarningDays,
        EnableDemoData = EnableDemoData, ReportDirectory = ReportDirectory,
        CloseToTray = CloseToTray, DashboardEnabled = DashboardEnabled,
        DashboardUseHttps = DashboardUseHttps,
        DeviceWatchEnabled = DeviceWatchEnabled,
        DashboardPort = DashboardPort, RequireDashboardToken = RequireDashboardToken,
        DashboardAllowLan = DashboardAllowLan,
        FloatingWidgetEnabled = FloatingWidgetEnabled,
        DashboardLanguage = DashboardLanguage,
        CheckUpdatesOnStart = CheckUpdatesOnStart,
        InternetProbeHost = InternetProbeHost, DnsProbeHost = DnsProbeHost, HttpProbeUrl = HttpProbeUrl,
        // Profiles are authored in the editor above (v1.9.0). Blank-named rows
        // are dropped and duplicate names keep the first definition, matching
        // the resolver's case-insensitive first-match behaviour.
        MonitoringProfiles = BuildProfiles(),
        ActiveMonitoringProfile = ActiveMonitoringProfile,
        // Settings profiles (v2.7.0, §2.5) are managed by their own section
        // below, not edited as page fields — carry the stored registry over
        // verbatim (deep-cloned, so the new object never aliases the live
        // one) or every ordinary Settings save would wipe the profiles.
        SettingsProfiles = SettingsProfileManager.Clone(_settings.Current).SettingsProfiles ?? [],
        ActiveSettingsProfileName = _settings.Current.ActiveSettingsProfileName,
        Scheduling = new SchedulingSettings
        {
            Enabled = SchedulingEnabled, RunKind = SchedulingRunKind, Target = SchedulingTarget,
            EveryHours = SchedulingEveryHours, ExportReport = SchedulingExportReport,
            UseTaskScheduler = SchedulingUseTaskScheduler,
            // Runtime state owned by the scheduler service — preserve it verbatim.
            LastRunUtc = _settings.Current.Scheduling?.LastRunUtc
        },
        AlertRepeatMinutes = AlertRepeatMinutes,
        MaintenanceWindows = BuildMaintenanceWindows(),
        HistoryRetentionDays = HistoryRetentionDays,
        WeeklyReport = new WeeklyReportSettings
        {
            Enabled = WeeklyReportEnabled, Day = WeeklyReportDay, Time = WeeklyReportTime,
            OutputFolder = WeeklyReportOutputFolder.Trim(),
            // Runtime state owned by the sender service — preserve it verbatim.
            LastSentWeekKey = _settings.Current.WeeklyReport?.LastSentWeekKey
        },
        GuiLanguage = GuiLanguage,
        GeoIpEndpoint = GeoIpEndpoint.Trim(),
        DashboardAutoRefresh = DashboardAutoRefresh,
        LowResourceMode = LowResourceMode,
        MultiTargetEnabled = MultiTargetEnabled,
        MultiTargetIntervalSeconds = MultiTargetIntervalSeconds,
        MutedTargetGroups = [.. MutedTargetGroupsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        MonitorTargets = BuildMonitorTargets(),
        Discovery = new DiscoverySettings
        {
            AlertOnNewDevice = DiscoveryAlertOnNewDevice,
            SubnetOverride = DiscoverySubnetOverride.Trim(),
            ScanTimeoutMs = DiscoveryScanTimeoutMs,
            WatchIntervalSeconds = DiscoveryWatchIntervalSeconds
        },
        SpeedTest = new SpeedTestSettings
        {
            DownloadUrl = SpeedTestDownloadUrl.Trim(),
            UploadUrl = SpeedTestUploadUrl.Trim(),
            DownloadBytes = SpeedTestDownloadBytes,
            ScheduledEnabled = SpeedTestScheduledEnabled,
            ScheduledIntervalHours = SpeedTestScheduledIntervalHours,
            BaselineAlertEnabled = SpeedTestBaselineAlertEnabled,
            BaselineSampleCount = _settings.Current.SpeedTest?.BaselineSampleCount ?? 5,
            BaselineDropThresholdPercent = SpeedTestBaselineDropThresholdPercent
        },
        SnmpDevices = BuildSnmpDevices(),
        SnmpPollSeconds = _settings.Current.SnmpPollSeconds,
        Notifications = new NotificationSettings
        {
            Enabled = NotificationsEnabled, SoundOnAlert = SoundOnAlert,
            DesktopNotificationsEnabled = DesktopNotificationsEnabled
        }
    };

    /// <summary>Duplicate-row count from the most recent <see cref="BuildMonitorTargets"/> (v2.7.0).</summary>
    private int _lastDuplicateTargetCount;

    private List<MonitorTarget> BuildMonitorTargets()
    {
        // v2.7.0 (Phase 0.2): building goes through the Core validator —
        // blank rows are dropped (counted by SaveAsync), duplicates keep the
        // first row and are counted here, and invalid non-blank hosts are
        // blocked by SaveAsync before this runs.
        var rows = MonitorTargetEdits
            .Where(e => !string.IsNullOrWhiteSpace(e.Host))
            .Select(e => (e.Name, e.Host, e.Group,
                Enum.TryParse<MonitorTargetKind>(e.Kind, ignoreCase: true, out var kind) ? kind : MonitorTargetKind.Ping,
                e.HttpUrl, e.Port, e.AlertsEnabled));
        var built = TargetHostValidator.BuildMonitorTargets(rows);
        _lastDuplicateTargetCount = built.Issues.Count(i => i.Reason == TargetHostValidationReason.Duplicate);
        return [.. built.Targets];
    }

    private List<SnmpDevice> BuildSnmpDevices()
    {
        var result = new List<SnmpDevice>();
        foreach (var edit in SnmpDeviceEdits)
        {
            if (string.IsNullOrWhiteSpace(edit.Host)) continue;
            result.Add(new SnmpDevice
            {
                Name = edit.Name.Trim(),
                Host = edit.Host.Trim(),
                Port = edit.Port is >= 1 and <= 65535 ? edit.Port : 161,
                Community = string.IsNullOrWhiteSpace(edit.Community) ? "public" : edit.Community,
                Version = Enum.TryParse<SnmpProtocolVersion>(edit.Version, ignoreCase: true, out var ver) ? ver : SnmpProtocolVersion.V2c,
                SecurityName = edit.SecurityName.Trim(),
                AuthProtocol = Enum.TryParse<SnmpAuthProtocol>(edit.AuthProtocol, ignoreCase: true, out var ap) ? ap : SnmpAuthProtocol.None,
                AuthPassword = edit.AuthPassword,
                PrivProtocol = Enum.TryParse<SnmpPrivProtocol>(edit.PrivProtocol, ignoreCase: true, out var pp) ? pp : SnmpPrivProtocol.None,
                PrivPassword = edit.PrivPassword
            });
        }
        return result;
    }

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
    private async Task SaveAsync()
    {
        // v2.2.0 (A3b): a TcpPort target with a port outside 1–65535 blocks the
        // save with a status message naming the target — it must not persist
        // silently and then fail every probe at runtime.
        foreach (var edit in MonitorTargetEdits)
        {
            if (Enum.TryParse<MonitorTargetKind>(edit.Kind, ignoreCase: true, out var kind)
                && kind == MonitorTargetKind.TcpPort
                && edit.Port is < 1 or > 65535)
            {
                SaveStatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.InvalidTcpPort",
                    "Cannot save: TCP target '{0}' has port {1}, outside 1–65535. Fix the port and save again."),
                    string.IsNullOrWhiteSpace(edit.Name) ? edit.Host : edit.Name.Trim(), edit.Port);
                _notifier.SetStatus(SaveStatusText);
                return;
            }
        }
        // v2.7.0 (Phase 0.2): a non-blank but invalid Host (not a hostname,
        // IPv4 or IPv6 address) blocks the save with a localized message
        // naming the row — it must not be silently dropped.
        foreach (var edit in MonitorTargetEdits)
        {
            if (string.IsNullOrWhiteSpace(edit.Host)) continue;
            var validation = TargetHostValidator.Validate(edit.Host);
            if (!validation.IsValid)
            {
                SaveStatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.InvalidTargetHost",
                    "Cannot save: target '{0}' has an invalid Host '{1}' ({2}). Fix the host (a hostname, IPv4 or IPv6 address) and save again."),
                    string.IsNullOrWhiteSpace(edit.Name) ? edit.Host.Trim() : edit.Name.Trim(), edit.Host.Trim(), validation.Reason);
                _notifier.SetStatus(SaveStatusText);
                return;
            }
        }
        // Rows with a blank Host are dropped by BuildMonitorTargets; count them
        // so the save result can say so instead of dropping them silently.
        var droppedBlankHosts = MonitorTargetEdits.Count(e => string.IsNullOrWhiteSpace(e.Host));
        var result = _settings.Save(BuildSettings());
        if (!result.Valid) { DialogService.Warning(result.Error, "Invalid settings"); return; }
        RefreshProfileNames();
        try
        {
            App.GetService<ThemeService>().ApplyTheme(Theme);
            App.GetService<LocalizationService>().Apply(GuiLanguage);
        }
        catch (Exception ex)
        {
            // Theme/language apply is best-effort — but no longer silent
            // (v2.5 audit).
            _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                $"Theme/language apply after save failed: {ex.GetType().Name}: {ex.Message}");
        }
        // v2.5 audit fix: the dashboard restart used to be fire-and-forget
        // (stop and start raced each other); await stop before start, the
        // same pattern ToggleDashboardAsync already used.
        var dashboard = App.GetService<WebDashboardService>();
        await dashboard.StopAsync();
        if (DashboardEnabled) await dashboard.StartAsync();
        RefreshDashboardStatus();
        // v2.1.0 live toggle: the floating widget follows the saved switch
        // without an app restart.
        var widget = App.GetService<FloatingWidgetService>();
        if (FloatingWidgetEnabled) widget.Show(); else widget.Hide();
        _ = SyncTaskSchedulerAsync();
        RefreshNotificationStatus();
        SaveStatusText = LocalizationService.Get("Str.Vm.Settings.Saved", "Settings saved.");
        // v2.3.0: a profile gateway that is a public host / the Internet
        // target itself saves fine but earns a visible warning — it would
        // make Gateway and Internet measure nearly the same path.
        foreach (var profile in Profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.GatewayTarget)) continue;
            var internet = string.IsNullOrWhiteSpace(profile.InternetHost) ? InternetProbeHost : profile.InternetHost;
            var warning = GatewayTargetClassifier.BuildWarning(
                GatewayTargetClassifier.Classify(profile.GatewayTarget, internet));
            if (warning is not null)
                SaveStatusText += $" Profile '{profile.Name.Trim()}': {warning}";
        }
        if (droppedBlankHosts > 0)
            SaveStatusText += string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.DroppedBlankHosts",
                " {0} target row(s) with an empty Host were dropped."), droppedBlankHosts);
        if (_lastDuplicateTargetCount > 0)
            SaveStatusText += string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.DuplicateTargets",
                " {0} duplicate target row(s) were skipped (same host, kind and port as an earlier row)."), _lastDuplicateTargetCount);
        // v2.6.0 (Phase 0, item 6): when a multi-target session is live, the
        // saved multi-target settings are applied to it by MonitoringViewModel
        // (restart with the new targets/interval, or stop when disabled) —
        // say so in the save result instead of leaving the user unsure
        // whether the running session picked the changes up. Best-effort:
        // the settings are already saved either way.
        try
        {
            if (App.GetService<MultiTargetMonitor>().State != MonitoringState.Stopped)
                SaveStatusText += LocalizationService.Get("Str.Vm.Settings.MultiTargetLiveApply",
                    " Multi-target monitoring is running: the new multi-target settings are applied to the live session (it restarts with the new targets).");
        }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.MultiTarget,
                $"Multi-target live-apply check after save failed: {ex.GetType().Name}: {ex.Message}");
        }
        _notifier.ShowToast(SaveStatusText, "Good");
        _notifier.SetStatus(SaveStatusText);
    }

    /// <summary>Keeps the Windows scheduled task in step with the saved
    /// schedule (v1.9.0); failures surface as a toast, never block the save.</summary>
    private async Task SyncTaskSchedulerAsync()
    {
        try
        {
            var (ok, error) = await TaskSchedulerService.SyncAsync(_settings.Current.Scheduling);
            if (!ok)
                _notifier.ShowToast("Windows Task Scheduler update failed: " + error, "Warning");
            else if (SchedulingUseTaskScheduler && SchedulingEnabled)
                _notifier.SetStatus("Scheduled diagnostics registered with Windows Task Scheduler.");
        }
        catch (Exception ex)
        {
            _notifier.ShowToast("Windows Task Scheduler update failed: " + ex.Message, "Warning");
        }
    }

    [RelayCommand]
    private void Reset()
    {
        if (!DialogService.Confirm("Restore all settings to their defaults?", "Reset settings")) return;
        var defaults = _settings.Reset();
        LoadFromSettings();
        _notifier.ShowToast("Settings restored to defaults.", "Informational");
    }

    [RelayCommand]
    private async Task BackupDatabaseAsync()
    {
        var path = DialogService.PickSaveFile("SQLite database|*.db", $"backup_{DateTime.Now:yyyyMMdd_HHmmss}.db", "Backup database");
        if (path is null) return;
        try
        {
            await _sessions.BackupDatabaseAsync(path);
            _notifier.ShowToast($"Database backed up to {path}", "Good");
        }
        catch (Exception ex) { DialogService.Error("Backup failed: " + ex.Message); }
    }

    [RelayCommand]
    private async Task PurgeOldAsync()
    {
        if (!DialogService.Confirm($"Delete ALL sessions older than {PurgeDays} days?\nThis cannot be undone.", "Purge old history")) return;
        try
        {
            var cutoff = DateTimeOffset.UtcNow.AddDays(-PurgeDays);
            var removed = await _sessions.PurgeOlderThanAsync(cutoff);
            // v2.9.0 (Part C, finding 2): the manual purge covers the
            // multi-target samples table too, with the same cutoff.
            var samples = await App.GetService<NetworkDiagnostic.Infrastructure.Repositories.MultiTargetSampleRepository>()
                .DeleteOlderThanAsync(cutoff);
            _notifier.ShowToast($"{removed} session(s) and {samples} multi-target sample(s) removed.", removed > 0 || samples > 0 ? "Good" : "Informational");
        }
        catch (Exception ex) { DialogService.Error("Purge failed: " + ex.Message); }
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
            var onScreen = BuildSettings().Notifications;
            var result = await notifications.SendTestAsync(onScreen);
            // v2.2.0 (A2): the test uses the on-screen values and ignores the
            // master switch, so it cannot prove real alerts will flow. Evaluate
            // the real-path gates against the SAVED settings and append the
            // verdict, saying so when the on-screen values are still unsaved.
            var saved = _settings.Current.Notifications ?? new NotificationSettings();
            var reasons = NotificationService.EvaluateRealAlertGates(saved);
            var verdict = reasons.Count == 0
                ? LocalizationService.Get("Str.Vm.Settings.RealAlertsReady", "Real alerts: ready.")
                : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.RealAlertsBlocked",
                    "Real alerts blocked: {0}"), string.Join("; ", reasons));
            var unsaved = onScreen.Enabled != saved.Enabled;
            if (unsaved)
                verdict += LocalizationService.Get("Str.Vm.Settings.RealAlertsUnsaved",
                    " (the verdict uses the SAVED settings — the values on screen are not saved yet)");
            RefreshNotificationStatus();
            if (result.Success)
            {
                _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.TestSent",
                    "Test notification sent via {0}."), string.Join(", ", result.ChannelsAttempted)) + " " + verdict, "Good");
                _notifier.SetStatus(LocalizationService.Get("Str.Vm.Settings.TestSentStatus", "Test notification sent.") + " " + verdict);
            }
            else
            {
                var detail = result.Errors.Count > 0
                    ? string.Join(" ", result.Errors)
                    : LocalizationService.Get("Str.Vm.Settings.NoChannel",
                        "No notification channel is enabled and configured.");
                _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Settings.TestFailed",
                    "Test notification failed: {0}"), detail) + " " + verdict, "Warning");
                _notifier.SetStatus(LocalizationService.Get("Str.Vm.Settings.TestFailedStatus", "Test notification failed.") + " " + verdict);
            }
        }
        catch (Exception ex)
        {
            DialogService.Error("Test notification failed: " + ex.Message);
        }
    }

    [RelayCommand]
    private void PickReportFolder()
    {
        var folder = DialogService.PickFolder("Select report output folder");
        if (folder is not null) ReportDirectory = folder;
    }

    [RelayCommand]
    private void PickWeeklyReportFolder()
    {
        var folder = DialogService.PickFolder(
            LocalizationService.Get("Str.Settings.WeeklyReportFolderTitle", "Select weekly report folder"));
        if (folder is not null) WeeklyReportOutputFolder = folder;
    }

    private void RefreshDashboardStatus()
    {
        var dashboard = App.GetService<WebDashboardService>();
        DashboardStatus = dashboard.IsRunning ? $"Running at {dashboard.Url}" : "Stopped.";
        DashboardShareUrl = dashboard.IsRunning ? dashboard.ShareUrl : "";
        DashboardLanUrl = dashboard.IsRunning ? dashboard.LanUrl : "";
    }

    /// <summary>Opens the read-only share link in the browser (v2.1.0).</summary>
#pragma warning disable CA1822 // [RelayCommand] methods must be instance members for the generated command property.
    [RelayCommand]
    private void OpenDashboardShare()
    {
        var dashboard = App.GetService<WebDashboardService>();
        if (dashboard.IsRunning) WebDashboardService.OpenInBrowser(dashboard.ShareUrl);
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
#pragma warning restore CA1822

    /// <summary>Exports all settings to a password-protected file (v1.9.0).</summary>
    [RelayCommand]
    private void ExportSettings()
    {
        var path = DialogService.PickSaveFile("Settings export|*.ndsp-settings.json",
            $"settings_{DateTime.Now:yyyyMMdd}.ndsp-settings.json", "Export settings");
        if (path is null) return;
        var password = DialogService.PromptPassword("Export settings",
            "Choose a password for the export file. The file contains your notification credentials, encrypted with this password.");
        if (password is null) return;
        try
        {
            System.IO.File.WriteAllText(path, SettingsTransfer.Export(_settings.Current, password), System.Text.Encoding.UTF8);
            _notifier.ShowToast("Settings exported (password-protected).", "Good");
        }
        catch (Exception ex) { DialogService.Error("Export failed: " + ex.Message); }
    }

    /// <summary>Imports settings from a password-protected export (v1.9.0),
    /// replacing the current settings after confirmation.</summary>
    [RelayCommand]
    private void ImportSettings()
    {
        var path = DialogService.PickOpenFile("Settings export|*.ndsp-settings.json;*.json", "Import settings");
        if (path is null) return;
        var password = DialogService.PromptPassword("Import settings", "Enter the password of the export file.");
        if (password is null) return;
        try
        {
            var imported = SettingsTransfer.Import(
                System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8), password);
            if (!DialogService.Confirm("Replace ALL current settings with the imported ones?", "Import settings")) return;
            var result = _settings.Save(imported);
            if (!result.Valid) { DialogService.Warning(result.Error, "Invalid settings"); return; }
            LoadFromSettings();
            _notifier.ShowToast("Settings imported.", "Good");
        }
        catch (Exception ex)
        {
            // v2.6.0 (item 4): ONE clear localized error for any corrupt /
            // invalid / wrong-password file; the technical detail goes to
            // the Diagnostics Log instead of the user-facing message.
            _diagnostics?.Add(DiagnosticsCategories.Service,
                "Settings import failed: " + ex.GetType().Name + ": " + ex.Message);
            DialogService.Error(
                LocalizationService.Get("Str.Settings.ImportInvalidFile",
                    "The selected file is not a valid settings export, or the password is wrong. No settings were changed."),
                LocalizationService.Get("Str.Settings.ImportTitle", "Import settings"));
        }
    }

    /// <summary>Collects a one-click support bundle (v1.9.0): redacted settings,
    /// environment info, the newest log file and a database backup, zipped into
    /// the Exports folder. Credentials never leave the machine inside it — the
    /// settings copy has its secret replaced with a marker.</summary>
    [RelayCommand]
    private async Task CollectSupportBundleAsync()
    {
        try
        {
            var root = OutputPaths.ExportsRoot(ReportDirectory);
            System.IO.Directory.CreateDirectory(root);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.CurrentCulture);
            var staging = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ndsp-bundle-" + stamp);
            System.IO.Directory.CreateDirectory(staging);
            try
            {
                var current = _settings.Current;
                var redacted = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
                    System.Text.Json.JsonSerializer.Serialize(current, AppSettings.JsonOptions), AppSettings.JsonOptions)
                    ?? new AppSettings();
                // v2.8.0: the bundle's remaining secrets are the SNMP
                // credentials — redact them exactly as the removed outbound
                // channel's credential was redacted before.
                foreach (var device in redacted.SnmpDevices ?? [])
                {
                    if (device is null) continue;
                    if (device.Community.Length > 0) device.Community = "***redacted***";
                    if (device.AuthPassword.Length > 0) device.AuthPassword = "***redacted***";
                    if (device.PrivPassword.Length > 0) device.PrivPassword = "***redacted***";
                }
                await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(staging, "settings-redacted.json"),
                    System.Text.Json.JsonSerializer.Serialize(redacted, AppSettings.JsonOptions));
                await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(staging, "info.txt"),
                    $"Network Diagnostic Suite Professional v{AppVersion.Value}\nCollected: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n" +
                    $"OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n" +
                    $"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}\n" +
                    $"Machine: {Environment.MachineName}\nSettings file: {_settings.SettingsFilePath}\n");
                var appData = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NetworkDiagnosticSuiteProfessional");
                var logsDir = System.IO.Path.Combine(appData, "logs");
                // v2.5 audit fix: the log copy and the zip ran synchronously
                // on the UI thread and froze the window; both move to the
                // thread pool.
                await Task.Run(() =>
                {
                    if (System.IO.Directory.Exists(logsDir))
                    {
                        var newestLog = new System.IO.DirectoryInfo(logsDir).GetFiles()
                            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                        newestLog?.CopyTo(System.IO.Path.Combine(staging, "latest.log"), overwrite: true);
                    }
                });
                await _sessions.BackupDatabaseAsync(System.IO.Path.Combine(staging, "data-backup.db"));
                var zipPath = System.IO.Path.Combine(root, $"support-bundle-{stamp}.zip");
                await Task.Run(() => System.IO.Compression.ZipFile.CreateFromDirectory(staging, zipPath));
                _notifier.ShowToast($"Support bundle saved: {zipPath}", "Good");
                _notifier.SetStatus("Support bundle collected.");
            }
            finally
            {
                try { System.IO.Directory.Delete(staging, recursive: true); } catch (Exception) { }
            }
        }
        catch (Exception ex) { DialogService.Error("Support bundle failed: " + ex.Message); }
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
        catch (Exception ex) { DialogService.Warning("Could not open the folder: " + ex.Message); }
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


/// <summary>One editable multi-target monitoring row (v2.0.0; Port added v2.1.0 for TcpPort targets).</summary>
public partial class MonitorTargetEdit : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private string _group = "";
    [ObservableProperty] private string _kind = "Ping";
    [ObservableProperty] private string _httpUrl = "";
    [ObservableProperty] private int _port;
    [ObservableProperty] private bool _alertsEnabled = true;
}

/// <summary>One editable SNMP device row (v2.0.0; v3 USM fields added v2.1.0).</summary>
public partial class SnmpDeviceEdit : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private int _port = 161;
    [ObservableProperty] private string _community = "public";
    [ObservableProperty] private string _version = "V2c";
    [ObservableProperty] private string _securityName = "";
    [ObservableProperty] private string _authProtocol = "None";
    [ObservableProperty] private string _authPassword = "";
    [ObservableProperty] private string _privProtocol = "None";
    [ObservableProperty] private string _privPassword = "";
}
