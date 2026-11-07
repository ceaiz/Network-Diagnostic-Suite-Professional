using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class TimelineViewModel : ObservableObject
{
    private readonly EventRepository _events;
    private readonly IUiNotifier _notifier;

    public TimelineViewModel(EventRepository events, IUiNotifier notifier)
    {
        _events = events; _notifier = notifier;
    }

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedSeverity = "All";
    [ObservableProperty] private string _selectedCategory = "All";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";

    public ObservableCollection<string> Severities { get; } = ["All", "Healthy", "Informational", "Warning", "Critical"];
    public ObservableCollection<string> Categories { get; } =
        ["All", "Connectivity", "Gateway", "Dns", "Latency", "PacketLoss", "Jitter", "Http", "Monitoring", "Diagnostic", "Security", "Bandwidth", "System"];
    public ObservableCollection<TimelineEvent> Events { get; } = [];

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var results = await _events.QueryAsync(null, null,
                SelectedSeverity == "All" ? null : SelectedSeverity,
                SelectedCategory == "All" ? null : SelectedCategory,
                string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(), 500);
            Events.Clear();
            foreach (var e in results)
                Events.Add(new TimelineEvent(e.Timestamp.ToLocalTime(), e.CategoryName, e.SeverityName, e.Target, e.Message, e.Evidence, e.SessionId));
            StatusText = $"{Events.Count} event(s).";
        }
        catch (Exception ex)
        {
            StatusText = "Loading events failed: " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void ExportCsv()
    {
        if (Events.Count == 0) { _notifier.ShowToast("No events to export.", "Warning"); return; }
        var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            $"events_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        var lines = new List<string> { "Timestamp,Category,Severity,Target,Message,Evidence" };
        foreach (var e in Events)
            lines.Add($"\"{e.Timestamp:O}\",\"{e.Category}\",\"{e.Severity}\",\"{e.Target}\",\"{e.Message.Replace("\"", "\"\"")}\",\"{e.Evidence.Replace("\"", "\"\"")}\"");
        System.IO.File.WriteAllLines(path, lines);
        _notifier.ShowToast($"Exported {Events.Count} events to {path}", "Good");
    }
}

public sealed record TimelineEvent(DateTimeOffset Timestamp, string Category, string Severity, string Target, string Message, string Evidence, long? SessionId)
{
    public string TimeText => Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
    public string SeverityColor => Severity switch
    {
        "Critical" => "#D95757",
        "Warning" => "#D9A13B",
        "Informational" => "#5B9BD5",
        _ => "#37B26C"
    };
}
