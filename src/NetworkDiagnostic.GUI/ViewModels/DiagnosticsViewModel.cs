using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Diagnostics;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public sealed partial class DiagnosticsViewModel : ObservableObject, IDisposable
{
    private readonly DiagnosticOrchestrator _orchestrator;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private CancellationTokenSource? _cancellation;

    private static readonly System.Text.Json.JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    // v2.4.0 (Phase 0, CA1001): the view model owns its run CTS. It is a DI
    // singleton, so the container disposes it at shutdown; an in-flight run
    // is cancelled first.
    public void Dispose()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public DiagnosticsViewModel(DiagnosticOrchestrator orchestrator, ISettingsService settings, IUiNotifier notifier)
    {
        _orchestrator = orchestrator; _settings = settings; _notifier = notifier;
        _orchestrator.StageProgress += (_, update) => _ = App.Current.Dispatcher.InvokeAsync(() => OnStageUpdate(update));
        Target = "1.1.1.1";
        StageStatus.Add(new StageRow("Network inventory", TestStatus.Pending, "", null));
        foreach (var name in new[] { "Ping", "DNS benchmark", "Traceroute", "HTTP probe", "TLS certificate", "TCP port scan", "LAN discovery", "Bandwidth test", "Path MTU", "Analysis" })
            StageStatus.Add(new StageRow(name, TestStatus.Pending, "", null));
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
    public ObservableCollection<StageRow> StageStatus { get; } = [];

    /// <summary>Exact selection the user made — "Run selected tests" must respect it, never silently run everything.</summary>
    public int SelectedTestCount => (RunPing ? 1 : 0) + (RunDnsBenchmark ? 1 : 0) + (RunTraceroute ? 1 : 0)
        + (RunHttp ? 1 : 0) + (RunTls ? 1 : 0) + (RunPorts ? 1 : 0) + (RunLanScan ? 1 : 0)
        + (RunBandwidth ? 1 : 0) + (RunMtu ? 1 : 0);

    private void OnStageUpdate(DiagnosticStageUpdate update)
    {
        var row = StageStatus.FirstOrDefault(r => string.Equals(r.Name, update.Stage, StringComparison.OrdinalIgnoreCase));
        if (row is null)
        {
            row = new StageRow(update.Stage, TestStatus.Pending, "", null);
            StageStatus.Add(row);
        }
        row.Apply(update);
        Output.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.StageLine", "[{0}] {1}: {2} — {3}"), DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture), update.Stage, update.State, update.Detail));
        ProgressText = $"{update.Stage}: {update.Detail}";
    }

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
        if (!quick && SelectedTestCount == 0)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Diagnostics.SelectTest", "Select at least one test to run."), "Warning");
            return;
        }
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        Findings.Clear(); Warnings.Clear(); Output.Clear(); QualityScore = null;
        ResultSummary = "";
        ResetStageRows(quick);
        var s = _settings.Current;

        // Quick mode = built-in fast preset. Custom mode runs exactly the selected tests.
        var options = new DiagnosticRunOptions(
            $"{(quick ? "Quick" : "Selected")} run {DateTime.Now:yyyy-MM-dd HH:mm}", Target.Trim(),
            s.PingCount, s.PingTimeoutMs, s.PingIntervalMs, s.TraceMaxHops, s.DnsTimeoutMs, s.HttpTimeoutMs,
            s.BandwidthMb, Network.KnownDnsResolvers.BenchmarkResolvers(s.DnsResolvers), s.ToWeights(),
            RunPing: quick || RunPing,
            RunDnsBenchmark: quick ? false : RunDnsBenchmark,
            RunTraceroute: quick ? false : RunTraceroute,
            RunHttp: quick || RunHttp,
            RunTls: quick ? false : RunTls,
            RunPorts: quick ? false : RunPorts,
            RunLanScan: quick ? false : RunLanScan,
            RunBandwidth: quick ? false : RunBandwidth,
            RunMtu: quick ? false : RunMtu,
            RunInventory: true);
        try
        {
            ProgressText = LocalizationService.Get("Str.Vm.Diagnostics.Running", "Running diagnostics…");
            Output.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.SessionStarted", "[{0}] Session started — target {1}, mode {2}"), DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture), options.Target, quick ? LocalizationService.Get("Str.Vm.Diagnostics.ModeQuick", "quick") : string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.ModeSelected", "selected ({0} test(s))"), SelectedTestCount)));
            var outcome = await _orchestrator.RunAsync(options, _cancellation.Token);
            foreach (var warning in outcome.Warnings) Warnings.Add(warning);
            foreach (var finding in outcome.Findings)
                Findings.Add(new FindingRow(finding.Severity.ToString(), finding.Title, finding.Evidence,
                    finding.PossibleCause, $"{finding.ConfidencePercent:F0}%", finding.Recommendation));
            QualityScore = outcome.QualityScore;
            QualityColor = outcome.QualityScore >= 75 ? "Good" : outcome.QualityScore >= 50 ? "Warning" : "Critical";
            Output.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.SessionComplete", "[{0}] Session {1} complete · score {2}/100 · {3} finding(s)"), DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture), outcome.SessionId, outcome.QualityScore, outcome.Findings.Count));
            if (outcome.Bandwidth is { } bw)
                Output.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.BandwidthLine", "    Bandwidth: ↓ {0} · ↑ {1}"), Format.Mbps(bw.DownloadMbps), Format.Mbps(bw.UploadMbps)));
            ResultSummary = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.ResultSummary", "Score {0}/100 · {1} finding(s) · {2} warning(s)"), outcome.QualityScore, outcome.Findings.Count, Warnings.Count);
            ProgressText = LocalizationService.Get("Str.Vm.Diagnostics.Done", "Done.");
            _lastOutcome = outcome;
            _notifier.SetStatus(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.Finished", "Diagnostics finished (session {0})."), outcome.SessionId));
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.Complete", "Diagnostics complete — quality {0}/100"), outcome.QualityScore), outcome.QualityScore >= 75 ? "Good" : "Warning");
        }
        catch (OperationCanceledException)
        {
            ProgressText = LocalizationService.Get("Str.Vm.Diagnostics.CancelledState", "Cancelled.");
            Output.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.RunCancelledLine", "[{0}] Run cancelled by the user."), DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture)));
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Diagnostics.Cancelled", "Diagnostic run cancelled."), "Informational");
        }
        catch (Exception ex)
        {
            ProgressText = LocalizationService.Get("Str.Vm.Diagnostics.FailedState", "Failed.");
            Warnings.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.RunFailedWarning", "Run failed: {0}"), ex.Message));
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.Failed", "Diagnostic run failed: {0}"), ex.Message), "Critical");
        }
        finally
        {
            IsBusy = false;
            _cancellation.Dispose();
            _cancellation = null;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy) _cancellation?.Cancel();
    }

    private void ResetStageRows(bool quick)
    {
        var run = quick
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Network inventory", "Ping", "HTTP probe", "Analysis" }
            : BuildSelectedStages();
        foreach (var row in StageStatus)
        {
            var state = run.Contains(row.Name) ? TestStatus.Pending : TestStatus.Skipped;
            row.Reset(state);
        }
    }

    private HashSet<string> BuildSelectedStages()
    {
        // v2.4.0 (Phase 0): conditional adds instead of inserting nulls for
        // disabled stages and removing them afterwards (CS8604).
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Network inventory",
            "Analysis"
        };
        if (RunPing) selected.Add("Ping");
        if (RunDnsBenchmark) selected.Add("DNS benchmark");
        if (RunTraceroute) selected.Add("Traceroute");
        if (RunHttp) selected.Add("HTTP probe");
        if (RunTls) selected.Add("TLS certificate");
        if (RunPorts) selected.Add("TCP port scan");
        if (RunLanScan) selected.Add("LAN discovery");
        if (RunBandwidth) selected.Add("Bandwidth test");
        if (RunMtu) selected.Add("Path MTU");
        return selected;
    }

    private DiagnosticRunOutcome? _lastOutcome;

    /// <summary>Saves the last diagnostic outcome as JSON into Exports/Test_…/Debug/.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (_lastOutcome is null)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Diagnostics.ExportFirst", "Run a diagnostic first, then export."), "Warning");
            return;
        }
        try
        {
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var file = Path.Combine(OutputPaths.EnsureSection(run, ExportSection.Debug),
                $"diagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            var o = _lastOutcome;
            var payload = new
            {
                o.SessionId, o.SessionName,
                generatedAt = DateTime.Now,
                qualityScore = o.QualityScore,
                warnings = o.Warnings,
                findings = o.Findings.Select(f => new { f.Severity, f.Title, f.Evidence, f.PossibleCause, f.ConfidencePercent, f.Recommendation }),
                pings = o.Pings.Select(p => new { p.Target, p.Statistics.Sent, p.Statistics.Received, lossPercent = Math.Round(p.Statistics.PacketLossPercent, 2), avgMs = p.Statistics.AverageMs }),
                dns = o.DnsResults.Select(d => new { d.Name, d.RecordType, d.Resolver, d.Success, elapsedMs = Math.Round(d.ElapsedMs, 1), answers = d.Answers }),
                traceroute = o.Traceroute?.Hops.Select(h => new { h.Hop, h.Address, h.Hostname, h.RttMs, h.TimedOut }),
                http = o.HttpResults.Select(h => new { h.Url, h.Success, h.StatusCode, totalMs = Math.Round(h.TotalMs, 1), headers = h.Headers }),
                ports = o.Ports.Select(p => new { p.Host, p.Port, State = p.State.ToString(), p.Service }),
                lan = o.LanHosts.Select(h => new { h.Address, h.Hostname, h.MacAddress, h.Responded, latencyMs = h.LatencyMs }),
                bandwidth = o.Bandwidth is null ? null : new { downMbps = o.Bandwidth.DownloadMbps, upMbps = o.Bandwidth.UploadMbps },
                mtu = o.Mtu is null ? null : new { o.Mtu.EstimatedMtu, o.Mtu.Detail }
            };
            await System.IO.File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(payload,
                IndentedJsonOptions));
            OutputPaths.WriteRunManifest(run, "Diagnostic run (Debug section)", AppVersion.Value);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Diagnostics.Exported", "Diagnostics exported: {0}"), OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)), "Good");
            OutputPaths.Reveal(run);
        }
        catch (Exception ex)
        {
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.ExportFailed", "Export failed: {0}"), ex.Message), "Critical");
        }
    }
}

public enum TestStatus { Pending, Running, Completed, Failed, Skipped }

/// <summary>Live per-test row for the Debug page: status chip, detail and duration update in real time.</summary>
public sealed partial class StageRow : ObservableObject
{
    public StageRow(string name, TestStatus status, string detail, double? durationMs)
    {
        Name = name;
        Status = status;
        Detail = detail;
        Duration = durationMs is null ? "" : $"{durationMs.Value / 1000.0:F1} s";
    }

    public string Name { get; }

    [ObservableProperty] private TestStatus _status;
    [ObservableProperty] private string _detail;
    [ObservableProperty] private string _duration;

    public string StatusLabel => Status switch
    {
        TestStatus.Pending => LocalizationService.Get("Str.Vm.Diagnostics.StatusQueued", "QUEUED"),
        TestStatus.Running => LocalizationService.Get("Str.Vm.Diagnostics.StatusRunning", "RUNNING"),
        TestStatus.Completed => LocalizationService.Get("Str.Vm.Diagnostics.StatusDone", "DONE"),
        TestStatus.Failed => LocalizationService.Get("Str.Vm.Diagnostics.StatusFailed", "FAILED"),
        _ => LocalizationService.Get("Str.Vm.Diagnostics.StatusSkipped", "SKIPPED")
    };

    public string StatusColor => Status switch
    {
        TestStatus.Running => "#2E6E9E",
        TestStatus.Completed => "#1E7B4B",
        TestStatus.Failed => "#C0392B",
        TestStatus.Skipped => "#5D6B7E",
        _ => "#5D6B7E"
    };

    public void Apply(DiagnosticStageUpdate update)
    {
        Status = update.State switch
        {
            DiagnosticStageState.Running => TestStatus.Running,
            DiagnosticStageState.Completed => TestStatus.Completed,
            _ => TestStatus.Failed
        };
        Detail = update.Detail;
        Duration = update.DurationMs > 0 ? $"{update.DurationMs / 1000.0:F1} s" : Duration;
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusColor));
    }

    public void Reset(TestStatus status)
    {
        Status = status;
        Detail = "";
        Duration = "";
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusColor));
    }
}

public sealed record FindingRow(string Severity, string Title, string Evidence, string PossibleCause, string Confidence, string Recommendation)
{
    // Badge background colors tuned so the white badge text passes WCAG AA (>= 4.5:1).
    public string SeverityColor => Severity switch
    {
        "Critical" => "#C0392B",
        "Warning" => "#8F620C",
        "Informational" => "#2E6E9E",
        "Healthy" => "#1E7B4B",
        _ => "#5D6B7E"
    };
}

public static class AppVersion
{
    public static string Value =>
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
}
