using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class TimelineViewModel : ObservableObject
{
    private static readonly System.Text.Json.JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };
    private readonly EventRepository _events;
    private readonly IUiNotifier _notifier;
    private readonly Core.Abstractions.ISettingsService _settings;

    public TimelineViewModel(EventRepository events, IUiNotifier notifier, Core.Abstractions.ISettingsService settings)
    {
        _events = events; _notifier = notifier; _settings = settings;
        Events.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEventsEmpty));
    }

    /// <summary>True when no events match the current filters; drives the empty state on the Timeline page.</summary>
    public bool IsEventsEmpty => Events.Count == 0;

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
                // v2.7.0 Phase 0.1 (timestamp policy): keep the unambiguous
                // instant in the record; local conversion happens only where
                // it is rendered (TimeText / export), never at load time.
                Events.Add(new TimelineEvent(e.Timestamp, e.CategoryName, e.SeverityName, e.Target, e.Message, e.Evidence, e.SessionId));
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Timeline.EventsCount", "{0} event(s)."), Events.Count);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Timeline.LoadFailed", "Loading events failed: {0}"), ex.Message);
        }
        finally { IsBusy = false; }
    }

    /// <summary>Exports the filtered event log as JSON into a new run's Logs section.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Events.Count == 0) { _notifier.ShowToast(LocalizationService.Get("Str.Vm.Timeline.NoEventsExport", "No events to export."), "Warning"); return; }
        try
        {
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var file = Path.Combine(OutputPaths.EnsureSection(run, ExportSection.Logs),
                $"events_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            var payload = Events.Select(e => new
            {
                time = e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
                e.Category, e.Severity, e.Target, e.Message, e.Evidence, e.SessionId
            });
            await System.IO.File.WriteAllTextAsync(file,
                System.Text.Json.JsonSerializer.Serialize(payload,
                    IndentedJsonOptions));
            OutputPaths.WriteRunManifest(run, $"Event log export ({Events.Count} events, Logs section)", AppVersion.Value);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Timeline.ExportedToast", "Exported {0} events to Exports/{1}"), Events.Count, OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)), "Good");
            OutputPaths.Reveal(run);
        }
        catch (Exception ex)
        {
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.ExportFailed", "Export failed: {0}"), ex.Message), "Critical");
        }
    }
}

public sealed record TimelineEvent(DateTimeOffset Timestamp, string Category, string Severity, string Target, string Message, string Evidence, long? SessionId)
{
    public string TimeText => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
    public string SeverityColor => Severity switch
    {
        "Critical" => "#E26666",
        "Warning" => "#D9A13B",
        "Informational" => "#5B9BD5",
        _ => "#37B26C"
    };
}
