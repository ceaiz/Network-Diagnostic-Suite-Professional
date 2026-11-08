using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Core.Time;
using NetworkDiagnostic.GUI.ViewModels;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Local web dashboard: a tiny read-only HTTP server on 127.0.0.1 that serves the
/// embedded single-page app, JSON APIs and a Server-Sent Events stream. The browser
/// page never reloads — new data is pushed over SSE.
/// </summary>
public sealed class WebDashboardService
{
    private readonly MonitoringViewModel _monitoring;
    private readonly TopologyViewModel _topology;
    private readonly NetworkInventoryService _inventory;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private HttpListener? _listener;
    private CancellationTokenSource? _cancellation;
    private readonly List<(HttpListenerResponse Response, StreamWriter Writer)> _clients = [];
    private readonly object _clientsSync = new();
    private readonly List<EventDto> _events = [];
    private readonly object _eventsSync = new();

    public bool IsRunning => _listener is not null && _listener.IsListening;
    public string Url => $"http://localhost:{Port}/";
    public int Port => _settings.Current.DashboardPort is >= 1024 and <= 65535 ? _settings.Current.DashboardPort : 8787;

    public event EventHandler<bool>? StateChanged;

    public WebDashboardService(MonitoringViewModel monitoring, TopologyViewModel topology,
        NetworkInventoryService inventory, ISettingsService settings, IUiNotifier notifier)
    {
        _monitoring = monitoring;
        _topology = topology;
        _inventory = inventory;
        _settings = settings;
        _notifier = notifier;

        _monitoring.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MonitoringViewModel.SampleCount) or nameof(MonitoringViewModel.State))
                _ = BroadcastAsync();
        };
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        _cancellation = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://localhost:{Port}/");
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        try
        {
            _listener.Start();
        }
        catch (Exception ex)
        {
            _listener = null;
            _notifier.ShowToast($"Web dashboard could not start on port {Port}: {ex.Message}", "Warning");
            return;
        }
        StateChanged?.Invoke(this, true);
        _notifier.SetStatus($"Web dashboard running at {Url}");
        _ = Task.Run(() => AcceptLoopAsync(_cancellation!.Token));
        _ = Task.Run(() => BroadcastLoopAsync(_cancellation!.Token));
        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        try
        {
            lock (_clientsSync)
            {
                foreach (var (_, writer) in _clients)
                {
                    try { writer.Dispose(); } catch (Exception) { }
                }
                _clients.Clear();
            }
            _cancellation?.Cancel();
            _listener!.Stop();
            _listener.Close();
        }
        catch (Exception) { /* stopping must never throw into shutdown */ }
        finally
        {
            _listener = null;
            StateChanged?.Invoke(this, false);
            _notifier.SetStatus("Web dashboard stopped.");
        }
        await Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && _listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().WaitAsync(ct); }
            catch (Exception) when (ct.IsCancellationRequested || _listener is null || !_listener.IsListening) { break; }
            catch (Exception) { continue; }
            _ = Task.Run(() => HandleAsync(context, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        var path = context.Request.Url?.AbsolutePath ?? "/";
        try
        {
            switch (path)
            {
                case "/":
                    await WriteTextAsync(context, DashboardAssets.Html, "text/html; charset=utf-8", ct);
                    break;
                case "/api/snapshot":
                    await WriteJsonAsync(context, BuildSnapshot(), ct);
                    break;
                case "/api/topology":
                    await WriteJsonAsync(context, BuildTopology(), ct);
                    break;
                case "/events":
                    await HandleEventsAsync(context, ct);
                    break;
                default:
                    context.Response.StatusCode = 404;
                    await WriteTextAsync(context, "Not found", "text/plain; charset=utf-8", ct);
                    break;
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // shutdown in progress — drop the connection
        }
        catch (Exception ex)
        {
            try { context.Response.StatusCode = 500; } catch (Exception) { }
            try { await WriteTextAsync(context, "Dashboard error: " + ex.Message, "text/plain; charset=utf-8", ct); }
            catch (Exception) { }
        }
        finally
        {
            try { context.Response.Close(); } catch (Exception) { }
        }
    }

    private async Task HandleEventsAsync(HttpListenerContext context, CancellationToken ct)
    {
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers["Cache-Control"] = "no-cache";
        response.KeepAlive = true;
        var writer = new StreamWriter(response.OutputStream) { AutoFlush = true };
        var pair = (response, writer);
        lock (_clientsSync) _clients.Add(pair);
        try
        {
            // Initial frame, then the broadcast loop pushes updates.
            await writer.WriteAsync($"data: {JsonSerializer.Serialize(BuildSnapshot(), JsonOpts)}\n\n");
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (Exception)
        {
            // client disconnected or server stopping
        }
        finally
        {
            lock (_clientsSync) _clients.Remove(pair);
        }
    }

    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(2000, ct); }
            catch (TaskCanceledException) { break; }
            await BroadcastAsync();
        }
    }

    private async Task BroadcastAsync()
    {
        if (!IsRunning) return;
        string frame;
        try { frame = $"data: {JsonSerializer.Serialize(BuildSnapshot(), JsonOpts)}\n\n"; }
        catch (Exception) { return; }
        List<(HttpListenerResponse, StreamWriter)> dead = [];
        lock (_clientsSync)
        {
            foreach (var (_, writer) in _clients)
            {
                try { writer.WriteAsync(frame).GetAwaiter().GetResult(); }
                catch (Exception) { dead.Add((null, writer)); }
            }
            if (dead.Count > 0)
                foreach (var item in dead) _clients.Remove(item);
        }
        await Task.CompletedTask;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never
    };

    private object BuildSnapshot()
    {
        RefreshPublicIpIfStale();
        var (state, sampleCount, availability, avgLatency, stability) = MonitoringInfo();
        return new
        {
            monitoring = new
            {
                state, sampleCount,
                availabilityPercent = Math.Round(availability, 1),
                avgLatencyMs = Math.Round(avgLatency, 1),
                stabilityScore = Math.Round(stability, 0)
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
            }
        };
    }

    private string? _publicIp;
    private DateTimeOffset _publicIpChecked = DateTimeOffset.MinValue;

    private object BuildTopology()
    {
        var graph = _topology.Graph;
        if (graph is null) return new { nodes = Array.Empty<object>(), edges = Array.Empty<object>() };
        return new
        {
            nodes = graph.Nodes.Select(n => new
            {
                n.Id, n.Label, ip = n.IpAddress, kind = n.Kind,
                status = n.Reachable ? "online" : "offline", latencyMs = n.LatencyMs, n.X, n.Y
            }),
            edges = graph.Edges.Select(e => new { from = e.FromId, to = e.ToId, verified = e.Verified, relation = e.Relation })
        };
    }

    private (string State, int SampleCount, double Availability, double AvgLatency, double Stability) MonitoringInfo()
    {
        try
        {
            return App.Current.Dispatcher.Invoke(() =>
                (StateName(_monitoring.State), _monitoring.SampleCount, _monitoring.AvailabilityPercent,
                 _monitoring.AvgLatency, _monitoring.StabilityScore));
        }
        catch (Exception)
        {
            return ("Unavailable", 0, 0, 0, 0);
        }
    }

    private void RefreshPublicIpIfStale()
    {
        if (DateTimeOffset.UtcNow - _publicIpChecked < TimeSpan.FromMinutes(10)) return;
        _publicIpChecked = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            var publicIpResult = await _inventory.GetPublicIpAsync();
            if (publicIpResult.PublicIp is not null) _publicIp = publicIpResult.PublicIp;
        });
    }

    private static string StateName(string state) =>
        string.IsNullOrWhiteSpace(state) ? "Stopped" : state;

    private object[] RecentEvents()
    {
        lock (_eventsSync) return [.. _events.Take(30).Select(e => (object)e)];
    }

    private static double[][] Series(TimeSeriesBuffer buffer)
    {
        var snap = buffer.SnapshotArray();
        var result = new double[snap.Length][];
        for (var i = 0; i < snap.Length; i++)
            result[i] = [snap[i].Time.ToUnixTimeSeconds(), Math.Round(snap[i].Value, 2)];
        return result;
    }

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

    private static async Task WriteTextAsync(HttpListenerContext context, string text, string contentType, CancellationToken ct)
    {
        context.Response.ContentType = contentType;
        var bytes = Encoding.UTF8.GetBytes(text);
        await context.Response.OutputStream.WriteAsync(bytes, ct);
    }

    private static async Task WriteJsonAsync(HttpListenerContext context, object payload, CancellationToken ct)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOpts);
        await context.Response.OutputStream.WriteAsync(bytes, ct);
    }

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
