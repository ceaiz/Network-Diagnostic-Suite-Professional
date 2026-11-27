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
    private readonly IUiNotifier _notifier;
    private readonly SmartSummaryService _smartSummary;

    public ReportsViewModel(ReportService reports, ISessionStore sessions, ISettingsService settings,
        IUiNotifier notifier, SmartSummaryService smartSummary)
    {
        _reports = reports; _sessions = sessions; _settings = settings; _notifier = notifier;
        _smartSummary = smartSummary;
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
    [ObservableProperty] private string _statusText = LocalizationService.Get("Str.Vm.Reports.InitialStatus", "Pick a session and report type, then generate.");

    public ObservableCollection<string> ReportTypes { get; } = ["Executive", "Technical", "Monitoring", "Comparison", "Uptime"];
    /// <summary>The two sessions compared by the Comparison report (v1.9.0:
    /// any two stored sessions, not just the two most recent).</summary>
    [ObservableProperty] private SessionRow? _compareFirst;
    [ObservableProperty] private SessionRow? _compareSecond;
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
            // Comparison defaults keep the old behaviour (two most recent) but
            // are freely changeable in the two pickers.
            CompareFirst ??= Sessions.ElementAtOrDefault(0);
            CompareSecond ??= Sessions.ElementAtOrDefault(1);
        }
        catch (Exception ex) { StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Reports.LoadFailed", "Loading sessions failed: {0}"), ex.Message); }
    }

    [RelayCommand]
    private async Task GenerateAsync()
    {
        if (IsBusy) return;
        if (SelectedReportType is not "Comparison" and not "Uptime" && SelectedSession is null)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Common.SelectSessionFirst", "Select a session first."), "Warning");
            return;
        }
        if (SelectedReportType == "Comparison"
            && (CompareFirst is null || CompareSecond is null || CompareFirst.Id == CompareSecond.Id))
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Reports.ComparePickTwo", "Pick two different sessions to compare."), "Warning");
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
                SelectedReportType is "Comparison" or "Uptime" ? null : SelectedSession!.Id,
                SelectedReportType == "Comparison" ? [CompareFirst!.Id, CompareSecond!.Id] : [],
                outputDir);
            StatusText = LocalizationService.Get("Str.Vm.Reports.GeneratingStatus", "Generating report (JSON, TXT, HTML, XLSX)…");
            var generated = await _reports.GenerateAsync(request);
            foreach (var g in generated) Generated.Add(g);
            OutputPaths.WriteRunManifest(run, $"{SelectedReportType} report (Reports section)", AppVersion.Value);
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Reports.GeneratedStatus", "Report generated in {0}\\Reports."), OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory));
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Reports.GeneratedToast", "{0} report generated (JSON, TXT, HTML, XLSX) in Exports/{1}"), SelectedReportType, OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)), "Good");
            _lastRunFolder = run;
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Reports.GenerationFailedStatus", "Report generation failed: {0}"), ex.Message);
            DialogService.Error(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Reports.GenerationFailedDialog", "Report generation failed:\n{0}"), ex.Message));
        }
        finally { IsBusy = false; }
    }

    /// <summary>Weekly smart summary (v2.9.0, Part B item 9): builds the
    /// last-7-days roll-up on demand and lists the written file with the
    /// generated reports. The same summary also generates automatically
    /// in the background when a week has passed (App startup).</summary>
    [RelayCommand]
    private async Task GenerateWeeklySummaryAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var path = await _smartSummary.GenerateAsync();
            Generated.Add(new GeneratedReport("TXT", path));
            StatusText = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Vm.Reports.WeeklySummaryDone", "Weekly smart summary written to {0}"), path);
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Reports.WeeklySummaryToast", "Weekly smart summary generated."), "Good");
        }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture,
                LocalizationService.Get("Str.Vm.Reports.WeeklySummaryFailed", "Weekly smart summary failed: {0}"), ex.Message);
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
        catch (Exception ex) { DialogService.Warning(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Reports.OpenFolderFailed", "Could not open the folder: {0}"), ex.Message)); }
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
