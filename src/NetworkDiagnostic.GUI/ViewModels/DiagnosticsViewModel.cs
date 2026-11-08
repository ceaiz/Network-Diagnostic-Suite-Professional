using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class DiagnosticsViewModel : ObservableObject
{
    private readonly DiagnosticOrchestrator _orchestrator;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;

    public DiagnosticsViewModel(DiagnosticOrchestrator orchestrator, ISettingsService settings, IUiNotifier notifier)
    {
        _orchestrator = orchestrator; _settings = settings; _notifier = notifier;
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

    public ObservableCollection<FindingRow> Findings { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<string> Output { get; } = [];

    private CancellationTokenSource? _runCts;

    [RelayCommand]
    private void RunQuick() => _ = RunAsync(quick: true);

    /// <summary>Cancels the running diagnostic session. Runs live in the view model (not the
    /// page), so switching navigation pages NEVER stops or resets a run — v1.2.0 fix.</summary>
    [RelayCommand]
    private void CancelRun()
    {
        if (!IsBusy) return;
        _runCts?.Cancel();
        ProgressText = "Cancelling…";
        Output.Add($"[{DateTime.Now:HH:mm:ss}] Cancellation requested.");
    }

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
        _runCts = new CancellationTokenSource();
        var s = _settings.Current;
        var options = new DiagnosticRunOptions(
            $"{(quick ? "Quick" : "Custom")} run {DateTime.Now:yyyy-MM-dd HH:mm}", Target.Trim(),
            s.PingCount, s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
            s.BandwidthMb, s.DnsResolvers, s.ToWeights(),
            RunPing: RunPing || quick, RunDnsBenchmark: (RunDnsBenchmark && !quick), RunTraceroute: RunTraceroute && !quick,
            RunHttp: RunHttp || quick, RunTls: RunTls && !quick, RunPorts: RunPorts && !quick,
            RunLanScan: RunLanScan && !quick, RunBandwidth: RunBandwidth && !quick, RunMtu: RunMtu && !quick,
            RunInventory: true);
        try
        {
            ProgressText = "Running diagnostics…";
            Output.Add($"[{DateTime.Now:HH:mm:ss}] Session started — target {options.Target}");
            var outcome = await _orchestrator.RunAsync(options, _runCts.Token);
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
            _notifier.SetStatus($"Diagnostics finished (session {outcome.SessionId}).");
            _notifier.ShowToast($"Diagnostics complete — quality {outcome.QualityScore}/100", outcome.QualityScore >= 75 ? "Good" : "Warning");
        }
        catch (OperationCanceledException)
        {
            ProgressText = "Cancelled.";
            Output.Add($"[{DateTime.Now:HH:mm:ss}] Session cancelled — partial results were kept.");
            _notifier.SetStatus("Diagnostic run cancelled.");
        }
        catch (Exception ex)
        {
            ProgressText = "Failed.";
            Warnings.Add("Run failed: " + ex.Message);
            _notifier.ShowToast("Diagnostic run failed: " + ex.Message, "Critical");
        }
        finally
        {
            IsBusy = false;
            _runCts?.Dispose();
            _runCts = null;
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
