using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Monitoring;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>
/// App diagnostics log page (v2.2.0, B7): a live view over the in-memory
/// <see cref="AppDiagnosticsLog"/> plus a header summary of the four surfaces
/// that used to fail silently — the web dashboard, Telegram /status,
/// multi-target monitoring and the last notification attempt. Named
/// "AppDiagnostics" because DiagnosticsViewModel/DiagnosticsPage already exist
/// (the diagnostic-run page); this page is the app-health log, not a test run.
/// </summary>
public partial class AppDiagnosticsViewModel : ObservableObject
{
    private readonly AppDiagnosticsLog _log;
    private readonly WebDashboardService _dashboard;
    private readonly TelegramStatusService _telegram;
    private readonly MultiTargetMonitor _multiTarget;
    private readonly INotificationService _notifications;
    private readonly ISettingsService _settings;

    public AppDiagnosticsViewModel(AppDiagnosticsLog log, WebDashboardService dashboard,
        TelegramStatusService telegram, MultiTargetMonitor multiTarget,
        INotificationService notifications, ISettingsService settings)
    {
        _log = log; _dashboard = dashboard; _telegram = telegram;
        _multiTarget = multiTarget; _notifications = notifications; _settings = settings;
        // Live append: EntryAdded carries no payload (the log is the source of
        // truth), so a refresh re-reads the snapshot on the UI thread.
        _log.EntryAdded += (_, _) => _ = App.Current.Dispatcher.InvokeAsync(Refresh);
        Refresh();
    }

    [ObservableProperty] private string _dashboardSummary = "";
    [ObservableProperty] private string _telegramSummary = "";
    [ObservableProperty] private string _multiTargetSummary = "";
    [ObservableProperty] private string _lastAttemptSummary = "";

    /// <summary>Log entries, newest first.</summary>
    public ObservableCollection<DiagnosticsLogRow> Entries { get; } = [];

    [RelayCommand]
    public void Refresh()
    {
        DashboardSummary = string.Format(CultureInfo.CurrentCulture, 
            LocalizationService.Get("Str.Vm.DiagLog.SummaryDashboard", "Web dashboard: {0}"),
            _dashboard.IsRunning
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.DiagLog.RunningAt", "running at {0}"), _dashboard.Url)
                : LocalizationService.Get("Str.Vm.DiagLog.NotRunning", "not running"));

        var none = LocalizationService.Get("Str.Vm.Settings.None", "none");
        TelegramSummary = string.Format(CultureInfo.CurrentCulture, 
            LocalizationService.Get("Str.Vm.DiagLog.SummaryTelegram", "Telegram /status: {0}"),
            _telegram.IsRunning
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.DiagLog.TelegramDetail",
                        "running — last poll {0}, last error: {1}"),
                    _telegram.LastPollUtc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)
                        ?? LocalizationService.Get("Str.Vm.Settings.Never", "never"),
                    _telegram.LastError ?? none)
                : LocalizationService.Get("Str.Vm.DiagLog.NotRunning", "not running")
                    + (_telegram.LastError is null ? "" : " — " + _telegram.LastError));

        var gate = MultiTargetGate.Evaluate(_settings.Current);
        MultiTargetSummary = string.Format(CultureInfo.CurrentCulture, 
            LocalizationService.Get("Str.Vm.DiagLog.SummaryMultiTarget", "Multi-target monitor: {0}"),
            _multiTarget.State + (string.IsNullOrWhiteSpace(gate.Reason) ? "" : " — " + gate.Reason));

        var attempt = _notifications.LastAttempt;
        LastAttemptSummary = string.Format(CultureInfo.CurrentCulture, 
            LocalizationService.Get("Str.Vm.DiagLog.SummaryLastAttempt", "Last notification attempt: {0}"),
            attempt is null
                ? LocalizationService.Get("Str.Vm.Settings.NoAttemptYet", "No notification attempt recorded yet.")
                : $"{attempt.TimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} " +
                  $"({(attempt.IsTest ? "test" : "real alert")}) — " +
                  (attempt.Result.Success
                      ? "sent via " + string.Join(", ", attempt.Result.ChannelsAttempted)
                      : attempt.Result.Errors.Count > 0
                          ? string.Join(" ", attempt.Result.Errors)
                          : "not sent"));

        Entries.Clear();
        foreach (var entry in _log.Snapshot().Reverse())
            Entries.Add(new DiagnosticsLogRow(
                entry.TimeUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), entry.Category, entry.Message));
    }
}

/// <summary>One row of the diagnostics log page.</summary>
public sealed record DiagnosticsLogRow(string Time, string Category, string Message);
