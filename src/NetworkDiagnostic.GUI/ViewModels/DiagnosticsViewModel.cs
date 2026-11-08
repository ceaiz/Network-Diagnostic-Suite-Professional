using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Reporting;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class DiagnosticsViewModel : ObservableObject
{
    private readonly DiagnosticOrchestrator _orchestrator;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly ReportService _reports;

    public DiagnosticsViewModel(DiagnosticOrchestrator orchestrator, ISettingsService settings, IUiNotifier notifier,
        ReportService reports)
    {
        _orchestrator = orchestrator; _settings = settings; _notifier = notifier; _reports = reports;
        Target = "1.1.1.1";
    }

    [ObservableProperty] private string _target;
    [ObservableProperty] private bool _runPing = true;
    [ObservableProperty] private bool _runDnsBenchmark = true;
    [ObservableProperty] private bool _runTraceroute = true;
    [ObservableProperty] private bool _runHttp = true;
    [ObservableProperty] private bool _runTls = true;
    [ObservableProperty] private bool _runPorts = true;
    [ObservableProperty] private bool _runLanScan;
    [ObservableProperty] private bool _runBandwidth;
    [ObservableProperty] private bool _runMtu = true;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _resultSummary = "";
    [ObservableProperty] private int? _qualityScore;
    [ObservableProperty] private string _qualityColor = "#93A5BC";
    [ObservableProperty] private bool _canExport;

    public ObservableCollection<FindingRow> Findings { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<string> Output { get; } = [];

    private long _lastSessionId;

    [RelayCommand]
    private void RunQuick() => _ = RunAsync(quick: true);

    [RelayCommand]
    private async Task RunAsync(bool quick = false)
    {
        if (IsBusy) return;
        var hostCheck = InputValidator.ValidateHost(Target);
        if (!hostCheck.Valid)
        {
            _notifier.ShowToast(hostCheck.Error, "Warning");
            return;
        }
        IsBusy = true;
        Findings.Clear(); Warnings.Clear(); Output.Clear(); QualityScore = null;
        ResultSummary = "";
        var s = _settings.Current;
        var options = new DiagnosticRunOptions(
            $"{(quick ? "Quick" : "Custom")} run {DateTime.Now:yyyy-MM-dd HH:mm}", Target.Trim(),
            s.PingCount, s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
            s.BandwidthMb, s.DnsResolvers, s.ToWeights(),
            RunPing: RunPing || quick, RunDnsBenchmark: (RunDnsBenchmark && !quick), RunTraceroute: RunTraceroute && !quick,
            RunHttp: RunHttp || quick, RunTls: RunTls && !quick, RunPorts: RunPorts && !quick,
            RunLanScan: RunLanScan && !quick, RunBandwidth: RunBandwidth && !quick, RunMtu: RunMtu && !quick,
            RunInventory: true, Parallel: s.ParallelDiagnostics);
        try
        {
            ProgressText = "Running diagnostics…";
            Output.Add($"[{DateTime.Now:HH:mm:ss}] Session started — target {options.Target}");
            var outcome = await _orchestrator.RunAsync(options);
            foreach (var warning in outcome.Warnings) Warnings.Add(warning);
            foreach (var finding in outcome.Findings)
                Findings.Add(new FindingRow(finding.Severity.ToString(), finding.Title, finding.Evidence,
                    finding.PossibleCause, $"{finding.ConfidencePercent:F0}%", finding.Recommendation));
            QualityScore = outcome.QualityScore;
            QualityColor = outcome.QualityScore >= 75 ? "#37B26C" : outcome.QualityScore >= 50 ? "#D9A13B" : "#D95757";
            Output.Add($"[{DateTime.Now:HH:mm:ss}] Session {outcome.SessionId} complete · score {outcome.QualityScore}/100 · {outcome.Findings.Count} finding(s)");
            if (outcome.Bandwidth is { } bw)
                Output.Add($"    Bandwidth: ↓ {Format.Mbps(bw.DownloadMbps)} · ↑ {Format.Mbps(bw.UploadMbps)}");
            ResultSummary = $"Score {outcome.QualityScore}/100 · {outcome.Findings.Count} finding(s) · {Warnings.Count} warning(s)";
            ProgressText = "Done.";
            _lastSessionId = outcome.SessionId;
            CanExport = true;
            _notifier.SetStatus($"Diagnostics finished (session {outcome.SessionId}).");
            _notifier.ShowToast($"Diagnostics complete — quality {outcome.QualityScore}/100", outcome.QualityScore >= 75 ? "Good" : "Warning");
        }
        catch (OperationCanceledException)
        {
            ProgressText = "Cancelled.";
        }
        catch (Exception ex)
        {
            ProgressText = "Failed.";
            Warnings.Add("Run failed: " + ex.Message);
            _notifier.ShowToast("Diagnostic run failed: " + ex.Message, "Critical");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Quick single-format export of the most recent finished run (JSON, CSV or HTML).</summary>
    [RelayCommand]
    private async Task ExportAsync(string? format)
    {
        format ??= "json";
        if (_lastSessionId <= 0)
        {
            _notifier.ShowToast("Run a diagnostic first, then export its result.", "Warning");
            return;
        }
        try
        {
            var outputDir = OutputPaths.ResolveReportDirectory(_settings);
            var generated = await _reports.ExportSessionAsync(_lastSessionId, format, outputDir);
            _notifier.ShowToast($"{format.ToUpperInvariant()} exported: {generated.FilePath}", "Good");
            _notifier.SetStatus($"{format.ToUpperInvariant()} export saved to {outputDir}.");
        }
        catch (Exception ex)
        {
            _notifier.ShowToast($"Export failed: {ex.Message}", "Critical");
        }
    }
}

public sealed record FindingRow(string Severity, string Title, string Evidence, string PossibleCause, string Confidence, string Recommendation)
{
    public string SeverityColor => Severity switch
    {
        "Critical" => "#D95757",
        "Warning" => "#D9A13B",
        "Informational" => "#5B9BD5",
        "Healthy" => "#37B26C",
        _ => "#93A5BC"
    };
}
