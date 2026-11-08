using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class HistoryViewModel : ObservableObject
{
    private readonly ISessionStore _sessions;
    private readonly DialogService _dialogs;
    private readonly IUiNotifier _notifier;
    private readonly ReportService _reports;

    public HistoryViewModel(ISessionStore sessions, DialogService dialogs, IUiNotifier notifier, ReportService reports)
    {
        _sessions = sessions; _dialogs = dialogs; _notifier = notifier; _reports = reports;
    }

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
            StatusText = $"{Sessions.Count} session(s) stored. Nothing is deleted automatically.";
        }
        catch (Exception ex) { StatusText = "Loading history failed: " + ex.Message; }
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

    // ---- v1.2.0: side-by-side comparison of two sessions ---------------------

    [ObservableProperty] private SessionRow? _compareA;
    [ObservableProperty] private SessionRow? _compareB;
    [ObservableProperty] private string _compareStatus = "Pick two sessions and press Compare.";

    public ObservableCollection<CompareRow> Comparison { get; } = [];

    [RelayCommand]
    private async Task CompareAsync()
    {
        if (CompareA is null || CompareB is null || ReferenceEquals(CompareA, CompareB))
        {
            _notifier.ShowToast("Select two different sessions to compare.", "Warning");
            return;
        }
        try
        {
            var a = await _sessions.GetSessionDetailAsync(CompareA.Id);
            var b = await _sessions.GetSessionDetailAsync(CompareB.Id);
            if (a is null || b is null) { _notifier.ShowToast("One of the sessions no longer exists.", "Warning"); return; }
            Comparison.Clear();
            double? aLat = a.PingResults.Select(p => p.Statistics.AverageMs).Where(v => v.HasValue).Select(v => v!.Value).Cast<double?>().FirstOrDefault();
            double? bLat = b.PingResults.Select(p => p.Statistics.AverageMs).Where(v => v.HasValue).Select(v => v!.Value).Cast<double?>().FirstOrDefault();
            double? aLoss = a.PingResults.Select(p => (double?)p.Statistics.PacketLossPercent).FirstOrDefault();
            double? bLoss = b.PingResults.Select(p => (double?)p.Statistics.PacketLossPercent).FirstOrDefault();
            Comparison.Add(new CompareRow("Quality score", a.Session.QualityScore, b.Session.QualityScore, "points"));
            Comparison.Add(new CompareRow("Average latency (ms)", aLat, bLat, "ms", LowerIsBetter: true));
            Comparison.Add(new CompareRow("Packet loss (%)", aLoss, bLoss, "%", LowerIsBetter: true));
            Comparison.Add(new CompareRow("Ping probes", a.PingResults.Count, b.PingResults.Count, ""));
            Comparison.Add(new CompareRow("DNS lookups", a.DnsResults.Count, b.DnsResults.Count, ""));
            Comparison.Add(new CompareRow("Traceroutes", a.Traceroutes.Count, b.Traceroutes.Count, ""));
            Comparison.Add(new CompareRow("HTTP probes", a.HttpResults.Count, b.HttpResults.Count, ""));
            Comparison.Add(new CompareRow("Monitor samples", a.MonitorSamples.Count, b.MonitorSamples.Count, ""));
            Comparison.Add(new CompareRow("Events", a.Events.Count, b.Events.Count, "", LowerIsBetter: true));
            if (a.Bandwidth is { } ba && b.Bandwidth is { } bb)
            {
                Comparison.Add(new CompareRow("Download (Mbps)", ba.DownloadMbps, bb.DownloadMbps, "Mbps"));
                Comparison.Add(new CompareRow("Upload (Mbps)", ba.UploadMbps, bb.UploadMbps, "Mbps"));
            }
            CompareStatus = $"Comparing: “{a.Session.Name}” (A) vs “{b.Session.Name}” (B). Green means B improved.";
        }
        catch (Exception ex) { CompareStatus = "Comparison failed: " + ex.Message; }
    }

    // ---- v1.2.0: one-click CSV / HTML export of the selected session --------

    [RelayCommand]
    private Task ExportCsvAsync() => ExportSelectedAsync(["csv"], "CSV");

    [RelayCommand]
    private Task ExportHtmlAsync() => ExportSelectedAsync(["html"], "HTML");

    private async Task ExportSelectedAsync(IReadOnlyList<string> formats, string label)
    {
        if (SelectedSession is null) { _notifier.ShowToast("Select a session first.", "Warning"); return; }
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NetworkDiagnosticReports");
            var generated = await _reports.ExportSessionFormatsAsync(SelectedSession.Id, dir, formats);
            var names = string.Join(", ", generated.Select(g => g.FilePath));
            _notifier.ShowToast($"{label} export saved: {names}", "Good");
        }
        catch (Exception ex) { _dialogs.Error($"{label} export failed: " + ex.Message); }
    }
}

public sealed record CompareRow(string Metric, double? ValueA, double? ValueB, string Unit, bool LowerIsBetter = false)
{
    public string TextA => ValueA?.ToString("F1") ?? "N/A";
    public string TextB => ValueB?.ToString("F1") ?? "N/A";
    public string Delta => ValueA.HasValue && ValueB.HasValue
        ? FormatDelta((ValueB.Value - ValueA.Value) * (LowerIsBetter ? -1 : 1))
        : "—";

    /// <summary>Green when session B improved on this metric, red when it regressed.</summary>
    public string DeltaColor => Delta.StartsWith('▲') ? "#37B26C" : Delta.StartsWith('▼') ? "#D95757" : "#93A5BC";

    private static string FormatDelta(double d) => d switch
    {
        > 0.05 => $"▲ {d:F1}",
        < -0.05 => $"▼ {Math.Abs(d):F1}",
        _ => "≈ 0"
    };
}

public sealed record SessionRow(long Id, string Name, string Type, DateTimeOffset StartedAt, int? QualityScore,
    double? AvgLatencyMs, double? AvgLossPercent, int EventCount, int SampleCount)
{
    public string StartedText => StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string ScoreText => QualityScore?.ToString() ?? "N/A";
    public string LatencyText => AvgLatencyMs.HasValue ? $"{AvgLatencyMs:F1} ms" : "N/A";
    public string LossText => AvgLossPercent.HasValue ? $"{AvgLossPercent:F1}%" : "N/A";
}
