using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class HistoryViewModel : ObservableObject
{
    private readonly ISessionStore _sessions;
    private readonly IUiNotifier _notifier;
    private readonly HistoryQuestionService? _historyQuestions;
    private readonly HistoryTrendRepository? _historyTrends;

    public HistoryViewModel(ISessionStore sessions, IUiNotifier notifier, HistoryQuestionService? historyQuestions = null,
        HistoryTrendRepository? historyTrends = null)
    {
        _sessions = sessions; _notifier = notifier;
        _historyQuestions = historyQuestions;
        _historyTrends = historyTrends;
        Sessions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsSessionsEmpty));
    }

    // ── v2.6.0 (Phase 2): history Q&A ──────────────────────────────────────

    [ObservableProperty] private string _questionText = "";
    [ObservableProperty] private string _questionAnswerText = "";

    /// <summary>Example questions shown as hint text under the question box;
    /// localized through the dictionaries like every other code-built label.</summary>
#pragma warning disable CA1822 // XAML-bound instance property ({Binding QuestionExamples}); must stay an instance member.
    public string QuestionExamples => LocalizationService.Get("Str.History.QuestionExamples",
        "Try: 'When did the internet drop today?', 'How many outages were there yesterday?', 'What was the worst latency this week?'");
#pragma warning restore CA1822

    /// <summary>Asks the template-based <see cref="HistoryQuestionService"/>
    /// and renders its structured answer as localized prose via
    /// <see cref="HistoryAnswerRenderer"/> (all rendering is from the
    /// structured <see cref="HistoryAnswer"/>, never from stored prose).</summary>
    [RelayCommand]
    public async Task AskQuestionAsync()
    {
        var texts = BuildQuestionTexts();
        if (_historyQuestions is null)
        {
            QuestionAnswerText = texts.NotUnderstood;
            return;
        }
        try
        {
            var answer = await _historyQuestions.AskAsync(QuestionText);
            QuestionAnswerText = HistoryAnswerRenderer.Render(answer, texts, CultureInfo.CurrentCulture);
        }
        catch (Exception ex)
        {
            QuestionAnswerText = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Vm.History.QuestionFailed", "Could not answer the question: {0}"), ex.Message);
        }
    }

    private static HistoryAnswerTexts BuildQuestionTexts() => new(
        NotUnderstood: LocalizationService.Get("Str.Qa.NotUnderstood", "I didn't understand that question — try one of the examples below."),
        NoOutages: LocalizationService.Get("Str.Qa.NoOutages", "No outages were recorded {0}."),
        OutageCount: LocalizationService.Get("Str.Qa.OutageCount", "There were {0} outage(s) {1}."),
        OutageListHeader: LocalizationService.Get("Str.Qa.OutageListHeader", "Outages {0}:"),
        OutageLine: LocalizationService.Get("Str.Qa.OutageLine", "{0} – {1} ({2})"),
        OutageOngoing: LocalizationService.Get("Str.Qa.OutageOngoing", "{0} – still ongoing"),
        LongestOutage: LocalizationService.Get("Str.Qa.LongestOutage", "The longest outage {0} lasted {1}."),
        WorstLatency: LocalizationService.Get("Str.Qa.WorstLatency", "The worst latency {0} was {1:F1} ms at {2} ({3})."),
        NoLatencyData: LocalizationService.Get("Str.Qa.NoLatencyData", "No latency measurements were recorded {0}."),
        WindowToday: LocalizationService.Get("Str.Qa.WindowToday", "today"),
        WindowYesterday: LocalizationService.Get("Str.Qa.WindowYesterday", "yesterday"),
        WindowThisWeek: LocalizationService.Get("Str.Qa.WindowThisWeek", "this week"),
        DurationDaysHours: LocalizationService.Get("Str.Qa.DurationDaysHours", "{0} d {1} h"),
        DurationHoursMinutes: LocalizationService.Get("Str.Qa.DurationHoursMinutes", "{0} h {1} min"),
        DurationMinutesSeconds: LocalizationService.Get("Str.Qa.DurationMinutesSeconds", "{0} min {1} s"),
        DurationSeconds: LocalizationService.Get("Str.Qa.DurationSeconds", "{0} s"));

    /// <summary>True when no sessions are listed; drives the empty state on the History page.</summary>
    public bool IsSessionsEmpty => Sessions.Count == 0;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private SessionRow? _selectedSession;

    public ObservableCollection<SessionRow> Sessions { get; } = [];

    // v2.6.0 (item 8): speed-test history chart data (download/upload over
    // time + trailing 7-day average lines), built by the pure
    // SpeedTestChartData from speedtest_results rows.
    public SpeedTestChartSeries? SpeedChart { get; private set; }
    public event EventHandler? SpeedChartReady;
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
            if (_historyTrends is not null)
            {
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    var rows = await _historyTrends.GetSpeedTestsAsync(now.AddDays(-90), now, 500);
                    SpeedChart = SpeedTestChartData.Build(rows.Select(r =>
                        new SpeedTestSample(r.TimestampUtc, r.DownloadMbps, r.UploadMbps)));
                    SpeedChartReady?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException)
                {
                    StatusText = "Speed-test history could not be loaded: " + ex.Message;
                }
            }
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
