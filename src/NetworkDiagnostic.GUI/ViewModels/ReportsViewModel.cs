using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class ReportsViewModel : ObservableObject
{
    private readonly ReportService _reports;
    private readonly ISessionStore _sessions;
    private readonly ISettingsService _settings;
    private readonly DialogService _dialogs;
    private readonly IUiNotifier _notifier;

    public ReportsViewModel(ReportService reports, ISessionStore sessions, ISettingsService settings,
        DialogService dialogs, IUiNotifier notifier)
    {
        _reports = reports; _sessions = sessions; _settings = settings; _dialogs = dialogs; _notifier = notifier;
        Sessions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsSessionsEmpty));
        Generated.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsGeneratedEmpty));
    }

    /// <summary>True when no sessions are listed; drives the empty state on the Reports page session list.</summary>
    public bool IsSessionsEmpty => Sessions.Count == 0;

    /// <summary>True when no report has been generated yet; drives the empty state on the generated-files list.</summary>
    public bool IsGeneratedEmpty => Generated.Count == 0;

    [ObservableProperty] private SessionRow? _selectedSession;
    [ObservableProperty] private string _selectedReportType = "Technical";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Pick a session and report type, then generate.";

    public ObservableCollection<string> ReportTypes { get; } = ["Executive", "Technical", "Monitoring", "Comparison"];
    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public ObservableCollection<GeneratedReport> Generated { get; } = [];
    public ObservableCollection<SectionOption> Sections { get; } =
    [
        new("Summary", true), new("Findings", true), new("Ping", true), new("Dns", true),
        new("Traceroute", true), new("HttpTls", true), new("Ports", true), new("Lan", true),
        new("Bandwidth", true), new("Mtu", true), new("Inventory", true),
        new("Monitoring", true)
    ];

    public async Task LoadSessionsAsync()
    {
        try
        {
            var list = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 100));
            Sessions.Clear();
            foreach (var s in list)
                Sessions.Add(new SessionRow(s.Id, s.Name, s.Type, s.StartedAt, s.QualityScore, s.AvgLatencyMs, s.AvgLossPercent, s.EventCount, s.SampleCount));
        }
        catch (Exception ex) { StatusText = "Loading sessions failed: " + ex.Message; }
    }

    [RelayCommand]
    private async Task GenerateAsync()
    {
        if (IsBusy) return;
        if (SelectedReportType != "Comparison" && SelectedSession is null)
        {
            _notifier.ShowToast("Select a session first.", "Warning");
            return;
        }
        if (SelectedReportType == "Comparison" && Sessions.Count < 2)
        {
            _notifier.ShowToast("The comparison report compares the two most recent sessions; store at least two.", "Warning");
            return;
        }
        IsBusy = true;
        Generated.Clear();
        try
        {
            // Every export request gets a dedicated run folder with one Reports subfolder.
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var outputDir = OutputPaths.EnsureSection(run, ExportSection.Reports);
            var request = new ReportRequest(
                SelectedReportType,
                $"{SelectedReportType} network report",
                BuildSections(),
                SelectedReportType == "Comparison" ? null : SelectedSession!.Id,
                [.. Sessions.Take(2).Select(s => s.Id)],
                outputDir);
            StatusText = "Generating report (JSON, TXT, HTML, XLSX)…";
            var generated = await _reports.GenerateAsync(request);
            foreach (var g in generated) Generated.Add(g);
            OutputPaths.WriteRunManifest(run, $"{SelectedReportType} report (Reports section)", AppVersion.Value);
            StatusText = $"Report generated in {OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)}\\Reports.";
            _notifier.ShowToast($"{SelectedReportType} report generated (JSON, TXT, HTML, XLSX) in Exports/{OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)}", "Good");
            _lastRunFolder = run;
        }
        catch (Exception ex)
        {
            StatusText = "Report generation failed: " + ex.Message;
            _dialogs.Error("Report generation failed:\n" + ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        var dir = _lastRunFolder ?? OutputPaths.LatestRunFolder(_settings.Current.ReportDirectory) ?? OutputPaths.ExportsRoot(_settings.Current.ReportDirectory);
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { _dialogs.Warning("Could not open the folder: " + ex.Message); }
    }

    private string? _lastRunFolder;

    private ReportSection BuildSections()
    {
        var sections = ReportSection.None;
        foreach (var option in Sections)
            if (option.Enabled && Enum.TryParse<ReportSection>(option.Name, out var parsed))
                sections |= parsed;
        return sections == ReportSection.None ? ReportSection.All : sections;
    }
}

public sealed record SectionOption(string Name, bool Enabled);
