using NetworkDiagnostic.Analytics;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Scoring;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class AnalyticsViewModel : ObservableObject
{
    private readonly ISessionStore _sessions;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;

    public AnalyticsViewModel(ISessionStore sessions, ISettingsService settings, IUiNotifier notifier)
    {
        _sessions = sessions; _settings = settings; _notifier = notifier;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = LocalizationService.Get("Str.Vm.Analytics.InitialStatus", "Analytics run against the most recent session.");
    [ObservableProperty] private int _qualityScore;
    [ObservableProperty] private string _qualityColor = "#93A5BC";
    [ObservableProperty] private string _stabilitySummary = "";

    public ObservableCollection<ComponentRow> Components { get; } = [];
    public ObservableCollection<FindingRow> Findings { get; } = [];
    public ObservableCollection<(string Label, double Value)> ComponentBars { get; } = [];

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var sessions = await _sessions.ListSessionsAsync(new SessionFilter(null, null, null, null, 1));
            if (sessions.Count == 0)
            {
                StatusText = LocalizationService.Get("Str.Vm.Analytics.NoSessions", "No sessions yet — run a diagnostic first.");
                return;
            }
            var detail = await _sessions.GetSessionDetailAsync(sessions[0].Id);
            if (detail is null) return;
            var input = new SessionAnalysisInput(detail.PingResults, detail.DnsResults, detail.Traceroutes,
                detail.HttpResults, detail.MonitorSamples, detail.Bandwidth, detail.Inventory, []);
            var (score, components) = new QualityScorer().Score(input, _settings.Current.ToWeights());
            QualityScore = score;
            QualityColor = score >= 75 ? "Good" : score >= 50 ? "Warning" : "Critical";
            Components.Clear(); ComponentBars.Clear();
            foreach (var c in components)
            {
                Components.Add(new ComponentRow(c.Name, $"{c.Score:F1}", $"{c.NormalizedWeight:P0}", c.Formula));
                ComponentBars.Add((c.Name, c.Score));
            }
            Findings.Clear();
            foreach (var f in new AnalyticsEngine().Analyze(input))
                Findings.Add(new FindingRow(f.Severity.ToString(), f.Title, f.Evidence, f.PossibleCause,
                    $"{f.ConfidencePercent:F0}%", f.Recommendation));
            StabilitySummary = detail.MonitorSamples.Count > 0
                ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Analytics.StabilityWithData", "Stability (monitoring window): {0:F0}/100 across {1} samples."), StabilityCalculator.Compute(detail.MonitorSamples), detail.MonitorSamples.Count)
                : LocalizationService.Get("Str.Vm.Analytics.StabilityNoData", "Stability is computed when monitoring data is available.");
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Analytics.AnalyzedSession", "Analyzed session '{0}'."), detail.Session.Name);
            BarsReady?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Analytics.Failed", "Analytics failed: {0}"), ex.Message);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Analytics.Failed", "Analytics failed: {0}"), ex.Message), "Warning");
        }
        finally { IsBusy = false; }
    }

    public event EventHandler? BarsReady;
}

public sealed record ComponentRow(string Name, string Score, string Weight, string Formula);
