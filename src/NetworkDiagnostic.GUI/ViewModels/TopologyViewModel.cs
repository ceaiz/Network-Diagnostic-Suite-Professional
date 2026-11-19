using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class TopologyViewModel : ObservableObject
{
    private readonly INetworkInventoryService _inventory;
    private readonly ILanDiscoveryService _lan;
    private readonly ITopologyService _topology;
    private readonly IPingService _ping;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _rediscoveryTimer;
    private TopologyGraph? _graph;
    private bool _probing;

    public TopologyViewModel(INetworkInventoryService inventory, ILanDiscoveryService lan,
        ITopologyService topology, IPingService ping, ISettingsService settings, IUiNotifier notifier)
    {
        _inventory = inventory; _lan = lan; _topology = topology; _ping = ping; _settings = settings; _notifier = notifier;
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _liveTimer.Tick += async (_, _) => await ProbeNodesAsync();
        // Live re-discovery (v2.1.0): while live mode is on, a full LAN scan
        // repeats on the configured interval so devices that join or leave
        // appear/disappear, not just change colour.
        _rediscoveryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Clamp(settings.Current.TopologyRediscoverySeconds, 30, 3600))
        };
        _rediscoveryTimer.Tick += async (_, _) => { if (IsLive && !IsBusy) await RefreshAsync(CancellationToken.None); };
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isLive;
    [ObservableProperty] private string _statusText = "Click Refresh to discover local devices (maximum 254 IPv4 candidates).";
    [ObservableProperty] private string _selectedNodeDetails = "";

    public ObservableCollection<string> NodeSummaries { get; } = [];

    /// <summary>The most recently built graph (read by the web dashboard).</summary>
    public TopologyGraph? Graph => _graph;

    public event EventHandler<TopologyGraph>? GraphReady;

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken ct)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            StatusText = "Collecting inventory and scanning the local subnet…";
            var inventory = await _inventory.CollectAsync(includeWifi: true, resolvePublicIp: false, ct);
            var hosts = await _lan.DiscoverAsync(600, 32, ct);
            _graph = await _topology.BuildAsync(inventory, hosts, ct);
            NodeSummaries.Clear();
            foreach (var node in _graph.Nodes)
                NodeSummaries.Add($"{node.Kind,-10} {node.IpAddress,-16} {(node.Reachable ? "online" : "offline")} {node.Label}");
            GraphReady?.Invoke(this, _graph);
            StatusText = $"Topology built: {_graph.Nodes.Count} node(s), {_graph.Edges.Count} link(s). " +
                         "Drag nodes, zoom with the wheel; green = ok, yellow = slow, red = down/critical.";
            if (IsLive) { _liveTimer.Start(); _rediscoveryTimer.Start(); } // restart the cycle after a manual rebuild
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = "Discovery failed: " + ex.Message;
            _notifier.ShowToast("Topology discovery failed: " + ex.Message, "Warning");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void ToggleLive()
    {
        if (IsLive)
        {
            _liveTimer.Stop();
            _rediscoveryTimer.Stop();
            IsLive = false;
            StatusText = "Live node status stopped.";
        }
        else
        {
            if (_graph is null)
            {
                _notifier.ShowToast("Run a discovery first, then enable live status.", "Warning");
                return;
            }
            IsLive = true;
            _liveTimer.Start();
            _rediscoveryTimer.Start();
            StatusText = "Live node status running — every node is pinged every 5 seconds, " +
                         $"and the LAN is re-discovered every {Math.Clamp(_settings.Current.TopologyRediscoverySeconds, 30, 3600)} seconds.";
            _ = ProbeNodesAsync();
        }
    }

    private async Task ProbeNodesAsync()
    {
        if (_probing || _graph is null) return;
        _probing = true;
        try
        {
            var timeout = Math.Max(_settings.Current.PingTimeoutMs, 800);
            // Probe first, update the UI once: a single batched dispatcher hop per
            // cycle instead of one synchronous Invoke per node. (The per-node
            // "Probing …" status line goes away; the final summary line is kept.)
            var results = new List<(TopologyNode Node, double? Ms)>();
            foreach (var node in _graph.Nodes.Where(n => n.Kind != "Local"))
            {
                var ms = await PingLatencyAsync(node.IpAddress, timeout);
                results.Add((node, ms));
            }
            _ = App.Current.Dispatcher.InvokeAsync(() =>
            {
                // Write live values back into the graph (v2.1.0) so node
                // details, exports and the web dashboard see the latest ping,
                // not just the discovery-time values.
                if (_graph is not null)
                {
                    var byId = results.ToDictionary(r => r.Node.Id, r => r.Ms);
                    var updated = _graph.Nodes.Select(n => byId.TryGetValue(n.Id, out var ms)
                        ? n with
                        {
                            Reachable = ms is not null,
                            LatencyMs = ms,
                            Health = TopologyHealth.Classify(ms is not null, ms,
                                _settings.Current.LatencyWarningMs, _settings.Current.LatencyCriticalMs)
                        }
                        : n).ToList();
                    _graph = new TopologyGraph(updated, _graph.Edges, DateTimeOffset.UtcNow);
                }
                foreach (var (node, ms) in results)
                {
                    NodeLiveStatus?.Invoke(this, (node.Id, ms is not null, ms));
                    for (var i = 0; i < NodeSummaries.Count; i++)
                        if (NodeSummaries[i].Contains(node.IpAddress, StringComparison.Ordinal))
                            NodeSummaries[i] = $"{node.Kind,-10} {node.IpAddress,-16} {(ms is not null ? "online" : "offline")} {node.Label}";
                }
                StatusText = $"Live status updated at {DateTime.Now:HH:mm:ss} — colors reflect the latest probe.";
            });
        }
        catch (Exception)
        {
            // A failed background probe must never surface as an unhandled error.
        }
        finally { _probing = false; }
    }

    private async Task<double?> PingLatencyAsync(string address, int timeoutMs)
    {
        try
        {
            var result = await _ping.PingOnceAsync(address, timeoutMs);
            return result.Statistics.Received > 0 ? result.Statistics.AverageMs : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public event EventHandler<(string NodeId, bool Online, double? LatencyMs)>? NodeLiveStatus;

    public void SelectNode(TopologyNode node)
    {
        SelectedNodeDetails = $"{node.Label}\nIP: {node.IpAddress}\nType: {node.Kind}\nStatus: {(node.Reachable ? "online (measured)" : "offline / not verified")}\nHealth: {node.Health}"
            + (node.MacAddress is null ? "" : $"\nMAC: {node.MacAddress}")
            + (node.MacAddress is null ? "" : $"\nVendor: {Network.MacVendorService.Lookup(node.MacAddress).Vendor ?? "unknown"}")
            + (node.LatencyMs.HasValue ? $"\nLatency: {node.LatencyMs:F1} ms" : "");
    }

    /// <summary>Saves the topology (JSON) and map (PNG, when available) into Exports/Test_…/Topology/.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (_graph is null)
        {
            _notifier.ShowToast("Discover the network first, then export.", "Warning");
            return;
        }
        try
        {
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var section = OutputPaths.EnsureSection(run, ExportSection.Topology);
            var file = Path.Combine(section, $"topology_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            var payload = new
            {
                generatedAt = DateTime.Now,
                nodes = _graph.Nodes.Select(n => new
                {
                    n.Id, n.Label, n.IpAddress, n.MacAddress, n.Kind,
                    status = n.Reachable ? "online" : "offline",
                    latencyMs = n.LatencyMs, x = Math.Round(n.X, 4), y = Math.Round(n.Y, 4),
                    vendor = n.MacAddress is null ? null : Network.MacVendorService.Lookup(n.MacAddress).Vendor
                }),
                edges = _graph.Edges.Select(e => new { e.FromId, e.ToId, e.Relation, e.Verified })
            };
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            OutputPaths.WriteRunManifest(run, "Network topology (Topology section)", AppVersion.Value);
            TopologyExportRequested?.Invoke(this, run);
            _notifier.ShowToast($"Topology exported:\n{OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)}", "Good");
        }
        catch (Exception ex)
        {
            _notifier.ShowToast("Export failed: " + ex.Message, "Critical");
        }
    }

    /// <summary>Raised so the page can render the topology PNG into the export run folder.</summary>
    public event EventHandler<string>? TopologyExportRequested;
}
