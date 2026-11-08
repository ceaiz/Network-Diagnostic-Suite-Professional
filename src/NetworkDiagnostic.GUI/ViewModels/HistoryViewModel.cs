using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class HistoryViewModel : ObservableObject
{
    private readonly ISessionStore _sessions;
    private readonly DialogService _dialogs;
    private readonly IUiNotifier _notifier;

    public HistoryViewModel(ISessionStore sessions, DialogService dialogs, IUiNotifier notifier)
    {
        _sessions = sessions; _dialogs = dialogs; _notifier = notifier;
    }

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private SessionRow? _selectedSession;
    [ObservableProperty] private SessionRow? _sessionA;
    [ObservableProperty] private SessionRow? _sessionB;
    [ObservableProperty] private string _comparisonSummary = "";

    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public ObservableCollection<string> SelectedDetails { get; } = [];
    public ObservableCollection<ComparisonRow> ComparisonRows { get; } = [];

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
            StatusText = $"{Sessions.Count} session(s) stored. Nothing is deleted automatically.";
        }
        catch (Exception ex) { StatusText = "Loading history failed: " + ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>Side-by-side comparison of two selected sessions (e.g. before/after a VPN).</summary>
    [RelayCommand]
    private async Task CompareAsync()
    {
        if (SessionA is null || SessionB is null)
        {
            _notifier.ShowToast("Choose two sessions to compare (A and B).", "Warning");
            return;
        }
        if (SessionA.Id == SessionB.Id)
        {
            _notifier.ShowToast("Pick two different sessions.", "Warning");
            return;
        }
        ComparisonRows.Clear();
        ComparisonSummary = "Loading sessions…";
        try
        {
            var detailA = await _sessions.GetSessionDetailAsync(SessionA.Id);
            var detailB = await _sessions.GetSessionDetailAsync(SessionB.Id);
            if (detailA is null || detailB is null)
            {
                ComparisonSummary = "One of the sessions could not be loaded.";
                return;
            }
            foreach (var row in Analytics.SessionComparer.Compare(detailA, detailB)) ComparisonRows.Add(row);
            var scoreA = detailA.Session.QualityScore;
            var scoreB = detailB.Session.QualityScore;
            ComparisonSummary = scoreA.HasValue && scoreB.HasValue
                ? $"Quality: {scoreA} → {scoreB} ({(scoreB - scoreA >= 0 ? "+" : "")}{scoreB - scoreA} points)"
                : "Quality scores not available for both sessions.";
            _notifier.ShowToast("Comparison ready.", "Good");
        }
        catch (Exception ex)
        {
            ComparisonSummary = "Comparison failed: " + ex.Message;
        }
    }

    internal static IEnumerable<ComparisonRow> BuildComparison(SessionDetail a, SessionDetail b) =>
        Analytics.SessionComparer.Compare(a, b);

    partial void OnSelectedSessionChanged(SessionRow? value) => _ = LoadDetailsAsync(value);

    private async Task LoadDetailsAsync(SessionRow? row)
    {
        SelectedDetails.Clear();
        if (row is null) return;
        try
        {
            var detail = await _sessions.GetSessionDetailAsync(row.Id);
            if (detail is null) return;
            SelectedDetails.Add($"Session: {detail.Session.Name} ({detail.Session.Type})");
            SelectedDetails.Add($"Started: {detail.Session.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            SelectedDetails.Add($"Ended:   {detail.Session.EndedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "in progress"}");
            SelectedDetails.Add($"Quality: {detail.Session.QualityScore?.ToString() ?? "N/A"}");
            SelectedDetails.Add($"Pings: {detail.PingResults.Count} · DNS: {detail.DnsResults.Count} · Traces: {detail.Traceroutes.Count}");
            SelectedDetails.Add($"HTTP: {detail.HttpResults.Count} · Ports: {detail.PortResults.Count} · LAN: {detail.LanHosts.Count}");
            SelectedDetails.Add($"Monitoring samples: {detail.MonitorSamples.Count} · Events: {detail.Events.Count}");
            if (detail.Bandwidth is { } bw)
                SelectedDetails.Add($"Bandwidth: ↓{bw.DownloadMbps:F2} / ↑{bw.UploadMbps:F2} Mbps");
            if (detail.PathMtu is { } mtu)
                SelectedDetails.Add($"Path MTU: {mtu.EstimatedMtu?.ToString() ?? "inconclusive"}");
        }
        catch (Exception ex) { SelectedDetails.Add("Could not load details: " + ex.Message); }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedSession is null) { _notifier.ShowToast("Select a session first.", "Warning"); return; }
        if (!_dialogs.Confirm($"Permanently delete session '{SelectedSession.Name}'?\nThis cannot be undone.", "Delete session")) return;
        await _sessions.DeleteSessionsAsync([SelectedSession.Id]);
        _notifier.ShowToast("Session deleted.", "Good");
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ExportSelectedAsync()
    {
        if (SelectedSession is null) { _notifier.ShowToast("Select a session first.", "Warning"); return; }
        var path = _dialogs.PickSaveFile("JSON session export|*.json", $"session_{SelectedSession.Id}.json", "Export session");
        if (path is null) return;
        try
        {
            await _sessions.ExportSessionAsync(SelectedSession.Id, path);
            _notifier.ShowToast($"Session exported to {path}", "Good");
        }
        catch (Exception ex) { _dialogs.Error("Export failed: " + ex.Message); }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var path = _dialogs.PickOpenFile("JSON session export|*.json", "Import session");
        if (path is null) return;
        try
        {
            var id = await _sessions.ImportSessionAsync(path);
            _notifier.ShowToast($"Session imported (id {id}).", "Good");
            await RefreshAsync();
        }
        catch (Exception ex) { _dialogs.Error("Import failed: " + ex.Message); }
    }

    [RelayCommand]
    private async Task BackupAsync()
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
}

public sealed record SessionRow(long Id, string Name, string Type, DateTimeOffset StartedAt, int? QualityScore,
    double? AvgLatencyMs, double? AvgLossPercent, int EventCount, int SampleCount)
{
    public string StartedText => StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string ScoreText => QualityScore?.ToString() ?? "N/A";
    public string LatencyText => AvgLatencyMs.HasValue ? $"{AvgLatencyMs:F1} ms" : "N/A";
    public string LossText => AvgLossPercent.HasValue ? $"{AvgLossPercent:F1}%" : "N/A";
}

