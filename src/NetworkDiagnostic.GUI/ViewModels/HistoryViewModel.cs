using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class HistoryViewModel : ObservableObject
{
    private readonly ISessionStore _sessions;
    private readonly IUiNotifier _notifier;

    public HistoryViewModel(ISessionStore sessions, IUiNotifier notifier)
    {
        _sessions = sessions; _notifier = notifier;
        Sessions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsSessionsEmpty));
    }

    /// <summary>True when no sessions are listed; drives the empty state on the History page.</summary>
    public bool IsSessionsEmpty => Sessions.Count == 0;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private SessionRow? _selectedSession;

    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public ObservableCollection<string> SelectedDetails { get; } = [];

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var filter = new SessionFilter(string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(), null, null, null, 300);
            var results = await _sessions.ListSessionsAsync(filter);
            Sessions.Clear();
            foreach (var s in results)
                Sessions.Add(new SessionRow(s.Id, s.Name, s.Type, s.StartedAt, s.QualityScore,
                    s.AvgLatencyMs, s.AvgLossPercent, s.EventCount, s.SampleCount));
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.SessionsStored", "{0} session(s) stored. Nothing is deleted automatically."), Sessions.Count);
        }
        catch (Exception ex) { StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.LoadFailed", "Loading history failed: {0}"), ex.Message); }
        finally { IsBusy = false; }
    }

    partial void OnSelectedSessionChanged(SessionRow? value) => _ = LoadDetailsAsync(value);

    private async Task LoadDetailsAsync(SessionRow? row)
    {
        SelectedDetails.Clear();
        if (row is null) return;
        try
        {
            var detail = await _sessions.GetSessionDetailAsync(row.Id);
            if (detail is null) return;
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailSession", "Session: {0} ({1})"), detail.Session.Name, detail.Session.Type));
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailStarted", "Started: {0}"), detail.Session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)));
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailEnded", "Ended:   {0}"), detail.Session.EndedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? LocalizationService.Get("Str.Vm.History.InProgress", "in progress")));
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailQuality", "Quality: {0}"), detail.Session.QualityScore?.ToString(CultureInfo.CurrentCulture) ?? LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A")));
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailCounts1", "Pings: {0} · DNS: {1} · Traces: {2}"), detail.PingResults.Count, detail.DnsResults.Count, detail.Traceroutes.Count));
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailCounts2", "HTTP: {0} · Ports: {1} · LAN: {2}"), detail.HttpResults.Count, detail.PortResults.Count, detail.LanHosts.Count));
            SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailCounts3", "Monitoring samples: {0} · Events: {1}"), detail.MonitorSamples.Count, detail.Events.Count));
            if (detail.Bandwidth is { } bw)
                SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailBandwidth", "Bandwidth: ↓{0:F2} / ↑{1:F2} Mbps"), bw.DownloadMbps, bw.UploadMbps));
            if (detail.PathMtu is { } mtu)
                SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailMtu", "Path MTU: {0}"), mtu.EstimatedMtu?.ToString(CultureInfo.CurrentCulture) ?? LocalizationService.Get("Str.Vm.History.Inconclusive", "inconclusive")));
        }
        catch (Exception ex) { SelectedDetails.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DetailLoadFailed", "Could not load details: {0}"), ex.Message)); }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedSession is null) { _notifier.ShowToast(LocalizationService.Get("Str.Vm.Common.SelectSessionFirst", "Select a session first."), "Warning"); return; }
        if (!DialogService.Confirm(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.DeleteConfirm", "Permanently delete session '{0}'?\nThis cannot be undone."), SelectedSession.Name), LocalizationService.Get("Str.Vm.History.DeleteTitle", "Delete session"))) return;
        await _sessions.DeleteSessionsAsync([SelectedSession.Id]);
        _notifier.ShowToast(LocalizationService.Get("Str.Vm.History.Deleted", "Session deleted."), "Good");
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ExportSelectedAsync()
    {
        if (SelectedSession is null) { _notifier.ShowToast(LocalizationService.Get("Str.Vm.Common.SelectSessionFirst", "Select a session first."), "Warning"); return; }
        var path = DialogService.PickSaveFile(LocalizationService.Get("Str.Vm.History.SessionExportFilter", "JSON session export|*.json"), $"session_{SelectedSession.Id}.json", LocalizationService.Get("Str.Vm.History.ExportTitle", "Export session"));
        if (path is null) return;
        try
        {
            await _sessions.ExportSessionAsync(SelectedSession.Id, path);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.ExportedTo", "Session exported to {0}"), path), "Good");
        }
        catch (Exception ex) { DialogService.Error(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.ExportFailed", "Export failed: {0}"), ex.Message)); }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var path = DialogService.PickOpenFile(LocalizationService.Get("Str.Vm.History.SessionExportFilter", "JSON session export|*.json"), LocalizationService.Get("Str.Vm.History.ImportTitle", "Import session"));
        if (path is null) return;
        try
        {
            var id = await _sessions.ImportSessionAsync(path);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.Imported", "Session imported (id {0})."), id), "Good");
            await RefreshAsync();
        }
        catch (Exception ex) { DialogService.Error(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.ImportFailed", "Import failed: {0}"), ex.Message)); }
    }

    [RelayCommand]
    private async Task BackupAsync()
    {
        var path = DialogService.PickSaveFile(LocalizationService.Get("Str.Vm.History.BackupFilter", "SQLite database|*.db"), $"backup_{DateTime.Now:yyyyMMdd_HHmmss}.db", LocalizationService.Get("Str.Vm.History.BackupTitle", "Backup database"));
        if (path is null) return;
        try
        {
            await _sessions.BackupDatabaseAsync(path);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.BackedUp", "Database backed up to {0}"), path), "Good");
        }
        catch (Exception ex) { DialogService.Error(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.History.BackupFailed", "Backup failed: {0}"), ex.Message)); }
    }
}

public sealed record SessionRow(long Id, string Name, string Type, DateTimeOffset StartedAt, int? QualityScore,
    double? AvgLatencyMs, double? AvgLossPercent, int EventCount, int SampleCount)
{
    public string StartedText => StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
    public string ScoreText => QualityScore?.ToString(CultureInfo.CurrentCulture) ?? LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A");
    public string LatencyText => AvgLatencyMs.HasValue ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.MsValue", "{0:F1} ms"), AvgLatencyMs.Value) : LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A");
    public string LossText => AvgLossPercent.HasValue ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Common.PercentValue", "{0:F1}%"), AvgLossPercent.Value) : LocalizationService.Get("Str.Vm.Common.NotAvailable", "N/A");
}
