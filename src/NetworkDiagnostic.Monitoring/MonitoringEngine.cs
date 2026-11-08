using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

public enum MonitoringState { Stopped, Running, Paused }

/// <summary>Pure threshold evaluation. Returns the alerts a sample should raise.</summary>
public static class AlertRules
{
    /// <summary>Score below which a single sample counts as a bad sample.</summary>
    private const double QualityDropPoints = 20;

    public static IReadOnlyList<NetworkEvent> Evaluate(
        MonitorSampleModel sample, double latencyWarningMs, double lossWarningPercent, double jitterWarningMs,
        bool previousInternetUp, bool previousGatewayUp, double? previousLossPercent,
        double? previousLatencyMs = null, double? previousJitterMs = null)
    {
        var alerts = new List<NetworkEvent>();
        if (previousGatewayUp && !sample.GatewayUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Gateway, EventSeverity.Critical, sample.GatewayMs.HasValue ? "gateway" : "gateway", "Gateway became unreachable."));
        if (!previousGatewayUp && sample.GatewayUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Gateway, EventSeverity.Informational, "gateway", "Gateway connectivity restored."));
        if (previousInternetUp && !sample.InternetUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Connectivity, EventSeverity.Critical, "internet", "Internet connectivity lost."));
        if (!previousInternetUp && sample.InternetUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Connectivity, EventSeverity.Informational, "internet", "Internet connectivity restored."));
        if (sample.InternetMs is > 0 && sample.InternetMs >= latencyWarningMs && (previousLatencyMs is null || previousLatencyMs < latencyWarningMs))
            alerts.Add(New(sample.Timestamp, EventCategory.Latency, EventSeverity.Warning, "internet",
                $"Latency {sample.InternetMs:F0} ms crossed the {latencyWarningMs:F0} ms threshold."));
        if (sample.LossPercent is > 0 && sample.LossPercent >= lossWarningPercent && (previousLossPercent is null || previousLossPercent < lossWarningPercent))
            alerts.Add(New(sample.Timestamp, EventCategory.PacketLoss, EventSeverity.Warning, "internet",
                $"Packet loss {sample.LossPercent:F1}% crossed the {lossWarningPercent:F1}% threshold."));
        if (sample.JitterMs is > 0 && sample.JitterMs >= jitterWarningMs && (previousJitterMs is null || previousJitterMs < jitterWarningMs))
            alerts.Add(New(sample.Timestamp, EventCategory.Jitter, EventSeverity.Warning, "internet",
                $"Jitter {sample.JitterMs:F0} ms crossed the {jitterWarningMs:F0} ms threshold."));
        if (!sample.DnsOk && sample.InternetUp)
            alerts.Add(New(sample.Timestamp, EventCategory.Dns, EventSeverity.Warning, "dns",
                "DNS probe failed while Internet reachability was confirmed."));
        return alerts;
    }

    private static NetworkEvent New(DateTimeOffset ts, EventCategory cat, EventSeverity sev, string target, string message) =>
        new(ts, cat, sev, target, message, message);

    /// <summary>
    /// Rolling per-sample quality used for degradation detection: converts one monitor
    /// sample into a 0-100 score the same way the report scorer weights latency, loss and jitter.
    /// </summary>
    public static int SampleQuality(MonitorSampleModel sample, double latencyWarningMs, double lossWarningPercent, double jitterWarningMs)
    {
        double score = 100;
        if (!sample.InternetUp) return 0;
        if (sample.InternetMs is { } latency)
        {
            if (latency > latencyWarningMs)
                score -= Math.Min(45, (latency - latencyWarningMs) / Math.Max(1, latencyWarningMs) * 30);
        }
        if (sample.LossPercent is { } loss)
            score -= Math.Min(35, loss / Math.Max(0.5, lossWarningPercent) * 8);
        if (sample.JitterMs is { } jitter && jitter > jitterWarningMs)
            score -= Math.Min(15, (jitter - jitterWarningMs) / Math.Max(1, jitterWarningMs) * 8);
        if (!sample.DnsOk) score -= 6;
        if (!sample.HttpOk) score -= 4;
        return (int)Math.Clamp(Math.Round(score), 0, 100);
    }

    /// <summary>
    /// Stateful quality-drop detector. Returns an alert when the rolling average falls at least
    /// <see cref="QualityDropPoints"/> points under the established baseline; the alert fires once
    /// per degradation (it re-arms only after recovery to baseline-5).
    /// </summary>
    public static NetworkEvent? EvaluateQualityDrop(
        int sampleQuality, double latencyWarningMs, double lossWarningPercent, double jitterWarningMs,
        ref double baseline, ref double rolling, ref bool degraded, int warmupSamples, ref int seen)
    {
        seen++;
        rolling = rolling <= 0 ? sampleQuality : rolling * 0.8 + sampleQuality * 0.2;
        if (seen <= warmupSamples)
        {
            baseline = rolling; // establish the baseline from the first window
            return null;
        }
        if (!degraded && rolling <= baseline - QualityDropPoints)
        {
            degraded = true;
            return New(DateTimeOffset.Now, EventCategory.Monitoring, EventSeverity.Warning, "quality",
                $"Network quality degraded: rolling score {rolling:F0}/100 is {baseline - rolling:F0} points below the recent baseline {baseline:F0}/100.");
        }
        if (degraded && rolling >= baseline - 5)
            degraded = false; // recovered — re-arm
        return null;
    }
}

/// <summary>
/// Long-running monitor loop. Guarantees a single active loop, supports pause/resume/stop,
/// never blocks the UI (all work is async) and persists each sample plus raised alerts.
/// </summary>
public sealed class MonitoringEngine
{
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly IHttpProbeService _http;
    private readonly IEventRecorder _events;
    private readonly IMeasurementPersistence _persister;
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile bool _paused;

    public MonitoringEngine(IPingService ping, IDnsService dns, IHttpProbeService http,
        IEventRecorder events, IMeasurementPersistence persister)
    {
        _ping = ping; _dns = dns; _http = http; _events = events; _persister = persister;
    }

    public MonitoringState State { get { lock (_sync) { return _loop is null || _loop.IsCompleted ? MonitoringState.Stopped : _paused ? MonitoringState.Paused : MonitoringState.Running; } } }

    public event EventHandler<MonitorSampleModel>? SampleCollected;
    public event EventHandler<NetworkEvent>? AlertRaised;
    public event EventHandler<MonitoringState>? StateChanged;

    /// <summary>
    /// Starts the monitoring loop. The returned task completes as soon as the loop has
    /// been started (it does NOT run for the lifetime of the monitor — awaiting it would
    /// hang the caller until StopAsync). Loop faults are observed internally so they
    /// surface through <see cref="StateChanged"/> instead of becoming unobserved tasks.
    /// </summary>
    public Task StartAsync(string? gateway, int intervalSeconds, double latencyWarningMs, double lossWarningPercent,
        double jitterWarningMs, long sessionId, CancellationToken externalCt = default)
    {
        lock (_sync)
        {
            if (_loop is not null && !_loop.IsCompleted)
                throw new InvalidOperationException("A monitoring loop is already running. Stop it before starting a new one.");
            _paused = false;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            _loop = RunLoopAsync(gateway, Math.Clamp(intervalSeconds, 1, 3600), latencyWarningMs,
                lossWarningPercent, jitterWarningMs, sessionId, _cts.Token);
            _ = _loop.ContinueWith(static t =>
            {
                // Observe loop faults so they never become unobserved task exceptions.
                _ = t.Exception;
            }, TaskContinuationOptions.OnlyOnFaulted);
            StateChanged?.Invoke(this, MonitoringState.Running);
            return Task.CompletedTask;
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_loop is { IsCompleted: false }) { _paused = true; StateChanged?.Invoke(this, MonitoringState.Paused); }
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_loop is { IsCompleted: false }) { _paused = false; StateChanged?.Invoke(this, MonitoringState.Running); }
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_sync)
        {
            cts = _cts; loop = _loop;
            _paused = false;
        }
        if (cts is not null)
        {
            cts.Cancel();
            if (loop is not null)
            {
                try { await loop.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException) { }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            }
        }
        lock (_sync)
        {
            _cts = null;
            _loop = null;
        }
        StateChanged?.Invoke(this, MonitoringState.Stopped);
    }

    private async Task RunLoopAsync(string? gateway, int intervalSeconds, double latencyWarningMs,
        double lossWarningPercent, double jitterWarningMs, long sessionId, CancellationToken ct)
    {
        var previousInternetUp = true;
        var previousGatewayUp = true;
        double? previousLoss = null;
        double? previousLatency = null;
        double qualityBaseline = 0, qualityRolling = 0;
        var qualityDegraded = false;
        var qualitySamplesSeen = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
            if (_paused) continue;
            var started = DateTimeOffset.UtcNow;
            var gatewayTask = gateway is null ? Task.FromResult<PingResult?>(null) : TryPingAsync(gateway, ct);
            var internetTask = TryPingAsync("1.1.1.1", ct);
            var dnsTask = TryDnsAsync(ct);
            var httpTask = TryHttpAsync(ct);
            try { await Task.WhenAll(gatewayTask, internetTask, dnsTask, httpTask); }
            catch (OperationCanceledException) { break; }
            var gatewayPing = gatewayTask.Result;
            var internetPing = internetTask.Result;
            var dnsResult = dnsTask.Result;
            var httpResult = httpTask.Result;

            var latency = internetPing?.Statistics.AverageMs;
            var jitter = latency.HasValue && previousLatency.HasValue ? Math.Abs(latency.Value - previousLatency.Value) : (double?)null;
            previousLatency = latency;
            var loss = internetPing?.Statistics.PacketLossPercent;
            var sample = new MonitorSampleModel(
                started, gatewayPing?.Statistics.AverageMs, latency, loss, jitter,
                dnsResult?.ElapsedMs, httpResult?.TotalMs,
                gatewayPing?.Statistics.Received > 0, internetPing?.Statistics.Received > 0,
                dnsResult?.Success == true, httpResult?.Success == true);

            var alerts = AlertRules.Evaluate(sample, latencyWarningMs, lossWarningPercent, jitterWarningMs,
                previousInternetUp, previousGatewayUp, previousLoss, latency, jitter).ToList();
            previousInternetUp = sample.InternetUp;
            previousGatewayUp = sample.GatewayUp;
            previousLoss = loss;

            // Rolling quality-drop detection (fires once per degradation, re-arms on recovery).
            var dropAlert = AlertRules.EvaluateQualityDrop(
                AlertRules.SampleQuality(sample, latencyWarningMs, lossWarningPercent, jitterWarningMs),
                latencyWarningMs, lossWarningPercent, jitterWarningMs,
                ref qualityBaseline, ref qualityRolling, ref qualityDegraded, 5, ref qualitySamplesSeen);
            if (dropAlert is not null) alerts.Add(dropAlert);

            SampleCollected?.Invoke(this, sample);
            await _persister.SaveMonitorSampleAsync(sessionId, sample);
            foreach (var alert in alerts)
            {
                AlertRaised?.Invoke(this, alert);
                await _events.RecordAsync(alert with { SessionId = sessionId });
            }
            var elapsed = DateTimeOffset.UtcNow - started;
            var remaining = TimeSpan.FromSeconds(intervalSeconds) - elapsed;
            if (remaining > TimeSpan.Zero)
            {
                try { await Task.Delay(remaining, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task<PingResult?> TryPingAsync(string target, CancellationToken ct)
    {
        try { return await _ping.PingOnceAsync(target, 1200, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    private async Task<DnsAnswer?> TryDnsAsync(CancellationToken ct)
    {
        try { return await _dns.QueryAsync("cloudflare.com", "A", null, 1800, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    private async Task<HttpProbeResultModel?> TryHttpAsync(CancellationToken ct)
    {
        try { return await _http.ProbeAsync("https://www.cloudflare.com", 2500, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }
}
