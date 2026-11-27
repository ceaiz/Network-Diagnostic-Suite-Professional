using System.IO;
using Microsoft.Extensions.Logging;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Infrastructure.Repositories;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.GUI.ViewModels;
using NetworkDiagnostic.Network;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Thin WPF adapter around <see cref="DashboardHttpServer"/> (the UI-free, testable server in
/// NetworkDiagnostic.Core). This class only supplies the WPF-bound snapshot provider
/// (marshaled through the Dispatcher with a timeout instead of blocking Invoke), generates the
/// per-session access token and owns the dashboard event feed.
/// </summary>
public sealed class WebDashboardService
{
    private readonly MonitoringViewModel _monitoring;
    private readonly NetworkInventoryService _inventory;
    private readonly IPingService _ping;
    private readonly IDnsService _dns;
    private readonly IHttpProbeService _http;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly Microsoft.Extensions.Logging.ILogger<WebDashboardService> _logger;
    private readonly AppDiagnosticsLog? _diagnostics;
    // v2.8.0 (Part E): Live Traffic view-model + the persisted multi-target
    // sample store, for the web dashboard's chart-parity sections. Both
    // optional: without them the sections/endpoints report unavailable.
    private readonly TrafficInspectorViewModel? _traffic;
    private readonly IMultiTargetSampleStore? _multiTargetSamples;
    private object? _targetsCache;
    private DateTimeOffset _targetsCacheAt = DateTimeOffset.MinValue;
    private DashboardHttpServer? _server;
    private string _token = DashboardHttpServer.GenerateAccessToken();
    private string _readOnlyToken = DashboardHttpServer.GenerateAccessToken();
    private readonly List<EventDto> _events = [];
    private readonly object _eventsSync = new();
    private volatile string? _publicIp;
    private DateTimeOffset _publicIpChecked = DateTimeOffset.MinValue;

    public bool IsRunning => _server is { IsRunning: true };
    /// <summary>URL scheme for every dashboard URL (v2.2.0 HTTPS toggle).</summary>
    private string Scheme => _settings.Current.DashboardUseHttps ? "https" : "http";
    /// <summary>Clean URL for status display (no token).</summary>
    public string Url => $"{Scheme}://localhost:{Port}/";
    /// <summary>URL to open in a browser — carries the access token when one is required.</summary>
    public string BrowserUrl
    {
        get
        {
            var require = _settings.Current.RequireDashboardToken;
            return require ? $"{Url}?t={_token}" : Url;
        }
    }

    /// <summary>Read-only share URL (v2.1.0): carries the share token, which the
    /// server honours for read routes only — control endpoints answer 403.
    /// Meaningful while the dashboard is running.</summary>
    public string ShareUrl => $"{Scheme}://localhost:{Port}/?t={_readOnlyToken}";

    /// <summary>Best LAN URL (v2.1.0) for opening the dashboard from another
    /// device when LAN access is enabled: the first up adapter's IPv4 address.
    /// Falls back to the localhost URL when no LAN address is found.</summary>
    public string LanUrl
    {
        get
        {
            try
            {
                foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                            && !System.Net.IPAddress.IsLoopback(addr.Address))
                            return $"{Scheme}://{addr.Address}:{Port}/";
                    }
                }
            }
            catch (Exception) { /* cosmetic helper — fall through to localhost */ }
            return Url;
        }
    }
    public int Port => _settings.Current.DashboardPort is >= 1024 and <= 65535 ? _settings.Current.DashboardPort : 8787;

    public event EventHandler<bool>? StateChanged;

    public WebDashboardService(MonitoringViewModel monitoring,
        NetworkInventoryService inventory, IPingService ping, IDnsService dns, IHttpProbeService http,
        ISettingsService settings, IUiNotifier notifier,
        Microsoft.Extensions.Logging.ILogger<WebDashboardService> logger,
        AppDiagnosticsLog? diagnostics = null,
        TrafficInspectorViewModel? traffic = null,
        IMultiTargetSampleStore? multiTargetSamples = null,
        IEventRecorder? eventRecorder = null,
        EventRepository? eventStore = null)
    {
        _monitoring = monitoring;
        _inventory = inventory;
        _ping = ping;
        _dns = dns;
        _http = http;
        _settings = settings;
        _notifier = notifier;
        _logger = logger;
        _diagnostics = diagnostics;
        _traffic = traffic;
        _multiTargetSamples = multiTargetSamples;

        _monitoring.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MonitoringViewModel.SampleCount) or nameof(MonitoringViewModel.State))
                _ = TriggerBroadcastAsync();
        };
        // v2.9.0 (Part 0, item 4): the web Live Traffic section rides the
        // SSE snapshot's traffic payload, which previously only changed
        // when Live Monitoring produced a sample — with Live Monitoring
        // stopped (the common case while inspecting traffic) the web
        // section never updated after connect and looked permanently
        // dead. The inspector's own chart tick now drives the broadcast,
        // exactly like the monitoring sample count does.
        if (_traffic is not null)
        {
            _traffic.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(TrafficInspectorViewModel.ChartTick)
                    or nameof(TrafficInspectorViewModel.IsRunning))
                    _ = TriggerBroadcastAsync();
            };
        }
        // v2.9.0 (Part C, finding 3): the dashboard events feed was never
        // populated in this host — RecordEvent had no caller and nothing
        // subscribed to the event recorder, so every snapshot served
        // events: [] forever. Mirror the Service host: subscribe to
        // EventRecorded and seed the newest stored events once.
        if (eventRecorder is not null)
            eventRecorder.EventRecorded += OnEventRecorded;
        if (eventStore is not null)
            _ = SeedEventsAsync(eventStore);
    }

    private void OnEventRecorded(object? sender, NetworkEvent e)
    {
        lock (_eventsSync)
        {
            _events.Insert(0, new EventDto(e.Timestamp.ToUnixTimeSeconds(), e.SeverityName, e.CategoryName, e.Message));
            while (_events.Count > 100) _events.RemoveAt(_events.Count - 1);
        }
        _ = TriggerBroadcastAsync();
    }

    private async Task SeedEventsAsync(EventRepository store)
    {
        try
        {
            var stored = await store.QueryAsync(null, null, null, null, null, 30);
            lock (_eventsSync)
            {
                // QueryAsync returns newest first; keep the live list's
                // newest-first order and never duplicate a live event
                // that arrived while the seed query ran.
                foreach (var e in stored)
                {
                    var dto = new EventDto(e.Timestamp.ToUnixTimeSeconds(), e.SeverityName, e.CategoryName, e.Message);
                    if (!_events.Contains(dto)) _events.Add(dto);
                }
                while (_events.Count > 100) _events.RemoveAt(_events.Count - 1);
            }
        }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.Dashboard, "Dashboard event seed failed: " + ex.Message);
        }
    }

    /// <summary>The app data directory (same construction as the composition
    /// root in App.xaml.cs and JsonSettingsService's default): the dashboard
    /// certificate lives there next to settings.json and data.db.</summary>
    private static string AppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NetworkDiagnosticSuiteProfessional");

    public async Task StartAsync()
    {
        if (IsRunning) return;
        // v2.9.1 (forensic fix): the access tokens are generated ONCE,
        // at construction, and stay stable for the whole process
        // lifetime. Regenerating them on every start (the old code)
        // invalidated every already-open browser page on each
        // stop/start cycle: the page kept presenting the previous
        // token, /events and /api/snapshot answered 401, and the
        // charts sat empty until a manual page refresh (the owner's
        // application.log, 2026-11-27 00:45–00:48: repeated
        // "Dashboard auth rejected (401)" right after restarts).
        var useHttps = _settings.Current.DashboardUseHttps;
        string? certThumbprint = null;
        if (useHttps)
        {
            // HTTPS (v2.2.0): make sure the self-signed dashboard certificate
            // exists before the server tries to bind the https:// prefix. The
            // http.sys binding itself is a one-time elevated netsh step — if the
            // bind then fails, the failure toast carries the exact commands.
            try
            {
                (certThumbprint, _) = DashboardCertificate.EnsureCertificate(AppDataDirectory);
                _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                    $"Dashboard HTTPS certificate ready (thumbprint {certThumbprint}).");
            }
            catch (Exception ex)
            {
                _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                    "Dashboard HTTPS certificate creation failed: " + ex.Message);
                _logger.LogWarning(ex, "Dashboard HTTPS certificate creation failed.");
                _notifier.ShowToast($"Web dashboard could not prepare its HTTPS certificate: {ex.Message}", "Warning");
                return;
            }
        }
        var server = new DashboardHttpServer(new DashboardServerOptions
        {
            Port = Port,
            UseHttps = useHttps,
            RequireToken = _settings.Current.RequireDashboardToken,
            AccessToken = _token,
            ReadOnlyToken = _readOnlyToken,
            AllowLanAccess = _settings.Current.DashboardAllowLan,
            WebAppManifest = DashboardAssets.Manifest,
            ServiceWorkerScript = DashboardAssets.ServiceWorker,
            PwaIconPng = DashboardAssets.IconPng,
            Html = DashboardAssets.ForLanguage(_settings.Current.DashboardLanguage),
            SnapshotProvider = BuildSnapshotAsync,
            StartMonitoring = ct => ControlMonitoringAsync(start: true, ct),
            StopMonitoring = ct => ControlMonitoringAsync(start: false, ct),
            RunProbe = RunProbeAsync,
            // v2.8.0 (Part E): chart-parity section endpoints (null when
            // this host has no such data — the server then answers 503).
            TrafficProvider = _traffic is null ? null : ct => BuildTrafficPayloadAsync(ct),
            MultiTargetProvider = _multiTargetSamples is null ? null : ct => BuildMultiTargetPayloadAsync(ct),
            Log = LogServerMessage
        });
        try
        {
            server.Start();
        }
        catch (Exception ex)
        {
            var guidance = _settings.Current.DashboardAllowLan
                ? " LAN access is on: Windows may require a URL ACL reservation (run the app once as administrator) or a firewall allowance for this port."
                : string.Empty;
            if (useHttps && certThumbprint is not null)
            {
                // The https:// prefix needs its one-time http.sys certificate
                // binding: give the user the exact commands, not a guess.
                guidance += " HTTPS is on: bind the dashboard certificate once from an elevated prompt: "
                    + string.Join(" ", DashboardCertificate.BuildNetshCommands(certThumbprint, Port))
                    + " — run once from an elevated prompt.";
            }
            _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                $"Dashboard start failed on port {Port}: {ex.Message}");
            _logger.LogWarning(ex, "Web dashboard start failed.");
            _notifier.ShowToast($"Web dashboard could not start on port {Port}: {ex.Message}{guidance}", "Warning");
            return;
        }
        _server = server;
        StateChanged?.Invoke(this, true);
        _diagnostics?.Add(DiagnosticsCategories.Dashboard, $"Dashboard started at {server.Url}");
        _notifier.SetStatus($"Web dashboard running at {Url}");
        await Task.CompletedTask;
    }

    /// <summary>Server log sink (v2.3.0, Task 3): every server message goes to
    /// the file logger as before, and the operational ones — warnings and
    /// failures (auth rejections, request/control/probe failures, skipped
    /// broadcasts, unavailable handlers) — also land in the Diagnostics Log,
    /// matching the Service host's wiring, where the server's Log goes
    /// straight to the diagnostics log. Routine start/stop/success messages
    /// are not duplicated there (StartAsync/StopAsync already record those).</summary>
    private void LogServerMessage(string message)
    {
        _logger.LogWarning("Web dashboard: {Message}", message);
        if (message.StartsWith("Warning:", StringComparison.Ordinal)
            || message.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("skipped", StringComparison.OrdinalIgnoreCase))
            _diagnostics?.Add(DiagnosticsCategories.Dashboard, message);
    }

    public async Task StopAsync()
    {
        var server = _server;
        _server = null;
        if (server is not null && server.IsRunning)
        {
            try { await server.StopAsync(); }
            catch (Exception ex)
            {
                // Stopping must never throw into shutdown, but it is recorded
                // (v2.3.0, Task 3) instead of vanishing.
                _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                    "Dashboard stop failed: " + ex.Message);
                _logger.LogWarning(ex, "Web dashboard stop failed.");
            }
        }
        // v2.4.0 (Phase 0): the server owns a CTS (IDisposable since Phase 0);
        // release it with the stopped server instead of dropping the reference.
        server?.Dispose();
        StateChanged?.Invoke(this, false);
        _diagnostics?.Add(DiagnosticsCategories.Dashboard, "Dashboard stopped.");
        _notifier.SetStatus("Web dashboard stopped.");
    }

    private async Task TriggerBroadcastAsync()
    {
        var server = _server;
        if (server is not null && server.IsRunning)
        {
            try { await server.BroadcastAsync(); }
            catch (Exception ex)
            {
                // A failed broadcast must never surface to the UI — but it is
                // recorded (v2.5 audit: no fully silent catches).
                _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                    $"Dashboard broadcast failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Runs the existing MonitoringViewModel start/stop commands on the UI thread, for the
    /// web dashboard's POST /api/monitoring/start|stop endpoints. No monitoring logic lives
    /// here: start goes through the generated <c>StartCommand</c> (the private
    /// <c>StartAsync</c> relay command, which validates the interval and creates the session),
    /// stop through the public <c>StopAsync</c> — the same calls the tray-menu toggle makes.
    /// Returns (false, user-facing error) when the state did not actually change, so the
    /// server can answer 409 instead of reporting a success that never happened.
    /// </summary>
    private async Task<(bool Ok, string? Error)> ControlMonitoringAsync(bool start, CancellationToken ct)
    {
        var dispatcher = App.Current?.Dispatcher;
        if (dispatcher is null) return (false, "The application UI thread is unavailable.");
        if (start && !_monitoring.StartEnabled) return (false, "Monitoring is already running or paused.");
        if (!start && !_monitoring.IsRunning) return (true, null); // stopping stopped monitoring is a no-op
        try
        {
            // The commands touch view-model state, the engine and the session store, all of
            // which expect the UI thread; never invoke them from the HTTP background thread.
            var operation = dispatcher.InvokeAsync(async () =>
            {
                if (start) await _monitoring.StartCommand.ExecuteAsync(null);
                else await _monitoring.StopAsync();
            });
            await operation.Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(15), ct);
        }
        catch (OperationCanceledException)
        {
            return (false, "Monitoring control timed out.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Web dashboard monitoring control failed.");
            return (false, "Monitoring control failed.");
        }
        // StartAsync validates the interval itself and only shows a toast when it is invalid,
        // so confirm the state actually changed instead of trusting the call to have worked.
        if (start && !_monitoring.IsRunning)
            return (false, "Monitoring did not start. Check the interval (1–3600 seconds) in the Windows app.");
        if (!start && _monitoring.IsRunning)
            return (false, "Monitoring did not stop.");
        _ = TriggerBroadcastAsync();
        return (true, null);
    }

    /// <summary>
    /// Runs one ad-hoc probe for POST /api/tools/run (v1.9.0). The services are
    /// the same singletons the Tools page uses; results are trimmed to the
    /// fields a quick check needs. Unknown tools and unusable targets are
    /// handler-reported failures (409), never exceptions.
    /// </summary>
    private async Task<(bool Ok, string? Error, object? Result)> RunProbeAsync(
        DashboardProbeRequest request, CancellationToken ct)
    {
        try
        {
            switch (request.Tool)
            {
                case "ping":
                {
                    var ping = await _ping.PingOnceAsync(request.Target, 2000, ct);
                    var stats = ping.Statistics;
                    return (true, null, (object)new
                    {
                        tool = "ping",
                        target = request.Target,
                        sent = stats.Sent,
                        received = stats.Received,
                        lossPercent = Math.Round(stats.PacketLossPercent, 1),
                        averageMs = stats.AverageMs is { } avg ? Math.Round(avg, 1) : (double?)null,
                        reachable = stats.Received > 0
                    });
                }
                case "dns":
                {
                    var answer = await _dns.QueryAsync(request.Target, "A", null, 3000, ct);
                    return (true, null, (object)new
                    {
                        tool = "dns",
                        target = request.Target,
                        success = answer.Success,
                        elapsedMs = Math.Round(answer.ElapsedMs, 1),
                        answers = answer.Answers,
                        error = answer.Error
                    });
                }
                case "http":
                {
                    var url = request.Target.Contains("://", StringComparison.Ordinal)
                        ? request.Target
                        : "https://" + request.Target;
                    var probe = await _http.ProbeAsync(url, 5000, ct);
                    return (true, null, (object)new
                    {
                        tool = "http",
                        target = url,
                        success = probe.Success,
                        statusCode = probe.StatusCode,
                        totalMs = Math.Round(probe.TotalMs, 1),
                        dnsMs = Math.Round(probe.DnsMs, 1),
                        tcpMs = Math.Round(probe.TcpMs, 1),
                        tlsMs = Math.Round(probe.TlsMs, 1),
                        ttfbMs = Math.Round(probe.TtfbMs, 1),
                        error = probe.Error
                    });
                }
                default:
                    return (false, $"Unknown tool '{request.Tool}'. Use ping, dns or http.", null);
            }
        }
        catch (OperationCanceledException)
        {
            return (false, "The probe timed out.", null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Web dashboard probe failed.");
            return (false, "The probe failed.", null);
        }
    }

    // ── v2.8.0 (Part E): Live Traffic + Multi-Target payloads ─────────────
    // The same payload objects ride in every SSE snapshot (fields
    // "traffic" / "targets") AND are served standalone by the new
    // GET /api/traffic and GET /api/multi-targets endpoints, so the SPA
    // renders identical data whichever path delivered it.

    private async Task<object?> BuildTrafficPayloadAsync(CancellationToken ct)
    {
        var dispatcher = App.Current?.Dispatcher;
        if (dispatcher is null) return BuildTrafficPayload();
        try
        {
            var task = dispatcher.InvokeAsync<object?>(BuildTrafficPayload).Task;
            return await task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                "Dashboard traffic payload build failed: " + ex.Message);
            return null;
        }
    }

    private object? BuildTrafficPayload()
    {
        var traffic = _traffic;
        if (traffic is null) return null;
        var heatPoints = traffic.ThroughputHistory
            .Select(b => new ChartPoint(b.Timestamp, b.InBytes + b.OutBytes))
            .ToList();
        var (heatValues, heatLabels) = ChartSeriesMath.Heatmap(heatPoints, days: 7);
        return new
        {
            running = traffic.IsRunning,
            series = new Dictionary<string, IReadOnlyList<double[]>>
            {
                ["tin"] = [.. traffic.Throughput.Select(b => new[] { (double)b.Timestamp.ToUnixTimeSeconds(), (double)b.InBytes })],
                ["tout"] = [.. traffic.Throughput.Select(b => new[] { (double)b.Timestamp.ToUnixTimeSeconds(), (double)b.OutBytes })]
            },
            protocols = traffic.ProtocolBars.Select(p => new { label = p.Label, value = p.Value }).ToArray(),
            destinations = traffic.DestinationBars.Select(p => new { label = p.Label, value = p.Value }).ToArray(),
            countries = traffic.CountryBars.Select(p => new { label = p.Label, value = p.Value }).ToArray(),
            heat = new
            {
                labels = heatLabels,
                values = Enumerable.Range(0, heatValues.GetLength(0))
                    .Select(r => Enumerable.Range(0, 24).Select(c => heatValues[r, c]).ToArray())
                    .ToArray()
            }
        };
    }

    private async Task<object?> BuildMultiTargetPayloadAsync(CancellationToken ct)
    {
        if (_multiTargetSamples is null) return null;
        // PERSISTED history through the exact chart query (item 6): last
        // 24 h, capped per target. Unreachable probes ride along as null
        // values so the web charts render them as gaps + markers.
        var stored = await _multiTargetSamples.QueryAsync(DateTimeOffset.UtcNow.AddHours(-24), 300);
        var series = stored.Select(s => (object)new
        {
            name = s.Name,
            host = s.Host,
            points = s.Points
                .Select(p => new object?[] { (double)p.Timestamp.ToUnixTimeSeconds(), p.LatencyMs })
                .ToArray()
        }).ToArray();
        // Live status rows come from the view model (UI thread).
        object? rows = null;
        var dispatcher = App.Current?.Dispatcher;
        if (dispatcher is not null)
        {
            try
            {
                var task = dispatcher.InvokeAsync<object?>(() => _monitoring.MultiTargets
                    .Select(r => (object)new
                    {
                        name = r.Name, host = r.Host, group = r.Group, status = r.Status,
                        latency = r.LatencyText, lastChecked = r.LastChecked, error = r.Error
                    }).ToArray()).Task;
                rows = await task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            }
            catch (Exception ex)
            {
                _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                    "Dashboard multi-target rows build failed: " + ex.Message);
            }
        }
        return new
        {
            latencyWarningMs = _settings.Current.LatencyWarningMs,
            targets = rows ?? Array.Empty<object>(),
            series
        };
    }

    private async Task<object?> BuildSnapshotAsync(CancellationToken ct)
    {
        // Refresh the cached multi-target payload at most every 10 s; the
        // store query is a DB read and must not ride every SSE frame.
        if (_multiTargetSamples is not null
            && DateTimeOffset.UtcNow - _targetsCacheAt > TimeSpan.FromSeconds(10))
        {
            try
            {
                _targetsCache = await BuildMultiTargetPayloadAsync(ct);
                _targetsCacheAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex)
            {
                _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                    "Dashboard multi-target payload refresh failed: " + ex.Message);
            }
        }
        var dispatcher = App.Current?.Dispatcher;
        if (dispatcher is null)
            return BuildSnapshot();
        try
        {
            // Never block a background thread on Dispatcher.Invoke: InvokeAsync + bounded wait,
            // with a minimal fallback snapshot when the UI thread is busy or shutting down.
            var task = dispatcher.InvokeAsync<object?>(BuildSnapshot).Task;
            return await task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        }
        catch (Exception ex)
        {
            // The fallback snapshot is still served, but the failure behind it
            // is recorded (v2.3.0, Task 3) instead of being indistinguishable
            // from a genuinely stopped monitor.
            _diagnostics?.Add(DiagnosticsCategories.Dashboard,
                "Dashboard snapshot build failed: " + ex.Message);
            _logger.LogWarning(ex, "Web dashboard snapshot build failed.");
            return new
            {
                monitoring = new { state = "Unavailable", sampleCount = 0, availabilityPercent = 0.0, avgLatencyMs = 0.0, stabilityScore = 0.0 },
                about = new { version = AppVersion.Value, runtime = "", publicIp = (string?)null },
                events = Array.Empty<object>(),
                series = new Dictionary<string, double[][]>()
            };
        }
    }

    private object BuildSnapshot()
    {
        RefreshPublicIpIfStale();
        var state = string.IsNullOrWhiteSpace(_monitoring.State) ? "Stopped" : _monitoring.State;
        return new
        {
            monitoring = new
            {
                state,
                _monitoring.SampleCount,
                availabilityPercent = Math.Round(_monitoring.AvailabilityPercent, 1),
                avgLatencyMs = Math.Round(_monitoring.AvgLatency, 1),
                stabilityScore = Math.Round(_monitoring.StabilityScore, 0)
            },
            about = new
            {
                version = AppVersion.Value,
                runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                publicIp = _publicIp
            },
            events = RecentEvents(),
            series = new Dictionary<string, IReadOnlyList<double[]>>
            {
                ["lat"] = Series(_monitoring.LatencySeries),
                ["loss"] = Series(_monitoring.LossSeries),
                ["jit"] = Series(_monitoring.JitterSeries),
                ["dns"] = Series(_monitoring.DnsSeries),
                ["http"] = Series(_monitoring.HttpSeries)
            },
            // v2.8.0 (Part E): chart-parity sections in the same frame.
            traffic = BuildTrafficPayload(),
            targets = _targetsCache
        };
    }

    private void RefreshPublicIpIfStale()
    {
        if (DateTimeOffset.UtcNow - _publicIpChecked < TimeSpan.FromMinutes(10)) return;
        _publicIpChecked = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                var publicIpResult = await _inventory.GetPublicIpAsync();
                if (publicIpResult.PublicIp is not null) _publicIp = publicIpResult.PublicIp;
            }
            catch (Exception) { /* public IP is cosmetic for the dashboard */ }
        });
    }

    private object[] RecentEvents()
    {
        lock (_eventsSync) return [.. _events.Take(30).Select(e => (object)e)];
    }

    // v2.9.1 (Item 2): the mapping lives in Core (DashboardSeries) so
    // the chart-series end-to-end test exercises the exact production
    // code path instead of a copy of it.
    private static double[][] Series(TimeSeriesBuffer buffer) => DashboardSeries.FromBuffer(buffer);

    /// <summary>Records an event for the dashboard feed; called by the app shell.</summary>
    public void RecordEvent(string severity, string category, string message)
    {
        lock (_eventsSync)
        {
            _events.Insert(0, new EventDto(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), severity, category, message));
            while (_events.Count > 100) _events.RemoveAt(_events.Count - 1);
        }
    }

    private sealed record EventDto(long Time, string Severity, string Category, string Message);

    /// <summary>Opens the given URL in the default browser.</summary>
    public static void OpenInBrowser(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Browsers can be unavailable in restricted environments; ignore.
        }
    }
}
