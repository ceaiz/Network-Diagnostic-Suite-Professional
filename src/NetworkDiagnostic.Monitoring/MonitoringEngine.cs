using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Monitoring;

public enum MonitoringState { Stopped, Running, Paused }

/// <summary>Pure threshold evaluation. Returns the alerts a sample should raise.</summary>
public static class AlertRules
{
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
}

/// <summary>
/// Long-running monitor loop. Guarantees a single active loop, supports pause/resume/stop,
/// never blocks the UI (all work is async) and persists each sample plus raised alerts.
/// The loop is fault-tolerant: transient storage errors are retried with backoff instead of
/// silently ending the monitoring session, and any self-termination is reported to the UI.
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
    private bool _stopRequested;
    private const int MaxConsecutiveFailures = 20;

    public MonitoringEngine(IPingService ping, IDnsService dns, IHttpProbeService http,
        IEventRecorder events, IMeasurementPersistence persister)
    {
        _ping = ping; _dns = dns; _http = http; _events = events; _persister = persister;
    }

    public MonitoringState State { get { lock (_sync) { return _loop is null || _loop.IsCompleted ? MonitoringState.Stopped : _paused ? MonitoringState.Paused : MonitoringState.Running; } } }

    public event EventHandler<MonitorSampleModel>? SampleCollected;
    public event EventHandler<NetworkEvent>? AlertRaised;
    public event EventHandler<MonitoringState>? StateChanged;
    /// <summary>Raised when the loop ends on its own (persistent storage errors and similar), not because the user stopped it.</summary>
    public event EventHandler<string>? LoopEndedUnexpectedly;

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
            _stopRequested = false;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            _loop = RunLoopAsync(gateway, Math.Clamp(intervalSeconds, 1, 3600), latencyWarningMs,
                lossWarningPercent, jitterWarningMs, sessionId, _cts.Token);
            _ = _loop.ContinueWith(static (t, state) =>
            {
                _ = t.Exception; // observe loop faults so they never become unobserved task exceptions
                var engine = (MonitoringEngine)state!;
                bool userStopped;
                lock (engine._sync) { userStopped = engine._stopRequested; }
                if (userStopped) return; // StopAsync already reported the state change.
                // A self-terminated loop must never leave the UI believing the monitor
                // is still running: report the real state plus the reason.
                var message = t.Exception?.GetBaseException().Message ?? "The monitoring loop ended unexpectedly.";
                engine.LoopEndedUnexpectedly?.Invoke(engine, message);
                engine.StateChanged?.Invoke(engine, MonitoringState.Stopped);
            }, this, TaskContinuationOptions.ExecuteSynchronously);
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
            _stopRequested = true;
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
        var consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            try
            {
                await Task.Delay(250, ct);
                if (_paused) continue;
                var sample = await CollectSampleAsync(gateway, ct);
                var latency = sample.InternetMs;
                var jitter = latency.HasValue && previousLatency.HasValue ? Math.Abs(latency.Value - previousLatency.Value) : (double?)null;
                previousLatency = latency;
                var alerts = AlertRules.Evaluate(sample, latencyWarningMs, lossWarningPercent, jitterWarningMs,
                    previousInternetUp, previousGatewayUp, previousLoss, latency, jitter);
                previousInternetUp = sample.InternetUp;
                previousGatewayUp = sample.GatewayUp;
                previousLoss = sample.LossPercent;

                SampleCollected?.Invoke(this, sample);
                await _persister.SaveMonitorSampleAsync(sessionId, sample);
                foreach (var alert in alerts)
                {
                    AlertRaised?.Invoke(this, alert);
                    await _events.RecordAsync(alert with { SessionId = sessionId });
                }
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                // Resilience guarantee: a transient storage error (for example database
                // contention while another page refreshes its history) must never silently
                // kill the monitor. Retry with backoff; stop only if it keeps failing.
                consecutiveFailures++;
                if (consecutiveFailures >= MaxConsecutiveFailures)
                {
                    LoopEndedUnexpectedly?.Invoke(this,
                        $"Monitoring stopped after {consecutiveFailures} consecutive storage failures: {ex.Message}");
                    StateChanged?.Invoke(this, MonitoringState.Stopped);
                    return;
                }
                SampleCollected?.Invoke(this, new MonitorSampleModel(
                    DateTimeOffset.UtcNow, null, null, null, null, null, null, false, false, false, false));
                try { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
                catch (OperationCanceledException) { return; }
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

    private async Task<MonitorSampleModel> CollectSampleAsync(string? gateway, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var gatewayTask = gateway is null ? Task.FromResult<PingResult?>(null) : TryPingAsync(gateway, ct);
        var internetTask = TryPingAsync("1.1.1.1", ct);
        var dnsTask = TryDnsAsync(ct);
        var httpTask = TryHttpAsync(ct);
        try { await Task.WhenAll(gatewayTask, internetTask, dnsTask, httpTask); }
        catch (OperationCanceledException) { throw; }
        var gatewayPing = gatewayTask.Result;
        var internetPing = internetTask.Result;
        var dnsResult = dnsTask.Result;
        var httpResult = httpTask.Result;

        return new MonitorSampleModel(
            started, gatewayPing?.Statistics.AverageMs, internetPing?.Statistics.AverageMs,
            internetPing?.Statistics.PacketLossPercent, null,
            dnsResult?.ElapsedMs, httpResult?.TotalMs,
            gatewayPing?.Statistics.Received > 0, internetPing?.Statistics.Received > 0,
            dnsResult?.Success == true, httpResult?.Success == true);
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
