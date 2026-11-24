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
using NetworkDiagnostic.Infrastructure.Repositories;

namespace NetworkDiagnostic.GUI.ViewModels;

public partial class TopologyViewModel : ObservableObject, IDisposable
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };
    private readonly INetworkInventoryService _inventory;
    private readonly ILanDiscoveryService _lan;
    private readonly ITopologyService _topology;
    private readonly IPingService _ping;
    private readonly ISettingsService _settings;
    private readonly IUiNotifier _notifier;
    private readonly MeasurementWriter? _snapshotStore;
    private readonly AppDiagnosticsLog? _diagnostics;
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _rediscoveryTimer;
    private TopologyGraph? _graph;
    private bool _probing;
    private bool _disposed;
    private CancellationTokenSource? _probeCancellation;
    private int _probeFailureCount;

    public TopologyViewModel(INetworkInventoryService inventory, ILanDiscoveryService lan,
        ITopologyService topology, IPingService ping, ISettingsService settings, IUiNotifier notifier,
        MeasurementWriter? snapshotStore = null, AppDiagnosticsLog? diagnostics = null)
    {
        _inventory = inventory; _lan = lan; _topology = topology; _ping = ping; _settings = settings; _notifier = notifier;
        _snapshotStore = snapshotStore; _diagnostics = diagnostics;
        StatusText = LocalizationService.Get("Str.Vm.Topology.RefreshPrompt",
            "Click Refresh to discover local devices (maximum 254 IPv4 candidates).");
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _liveTimer.Tick += OnLiveTimerTick;
        // Live re-discovery (v2.1.0): while live mode is on, a full LAN scan
        // repeats on the configured interval so devices that join or leave
        // appear/disappear, not just change colour.
        _rediscoveryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Clamp(settings.Current.TopologyRediscoverySeconds, 30, 3600))
        };
        _rediscoveryTimer.Tick += OnRediscoveryTimerTick;
    }

    // v2.5 audit fix: named handlers (the anonymous async lambdas could not
    // be unsubscribed, and this view model was not disposable at all).
    private async void OnLiveTimerTick(object? sender, EventArgs e)
    {
        try { await ProbeNodesAsync(); }
        catch (Exception ex) { LogProbeFailure(ex); }
    }

    private async void OnRediscoveryTimerTick(object? sender, EventArgs e)
    {
        try { if (IsLive && !IsBusy) await RefreshAsync(CancellationToken.None); }
        catch (Exception ex)
        {
            _diagnostics?.Add(DiagnosticsCategories.Topology,
                $"Topology re-discovery faulted: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Stops both timers, unsubscribes their handlers and cancels
    /// any in-flight probe cycle (v2.5 audit fix).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _liveTimer.Stop();
        _rediscoveryTimer.Stop();
        _liveTimer.Tick -= OnLiveTimerTick;
        _rediscoveryTimer.Tick -= OnRediscoveryTimerTick;
        _probeCancellation?.Cancel();
        GC.SuppressFinalize(this);
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isLive;
    [ObservableProperty] private string _statusText = "Click Refresh to discover local devices (maximum 254 IPv4 candidates).";
    [ObservableProperty] private string _selectedNodeDetails = "";

    /// <summary>Plain-text result of the last snapshot save / comparison (v2.2.0).</summary>
    [ObservableProperty] private string _snapshotDiffText = "";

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
            StatusText = LocalizationService.Get("Str.Vm.Topology.Collecting",
                "Collecting inventory and scanning the local subnet…");
            var inventory = await _inventory.CollectAsync(includeWifi: true, resolvePublicIp: false, ct);
            var hosts = await _lan.DiscoverAsync(600, 32, ct);
            _graph = await _topology.BuildAsync(inventory, hosts, ct);
            NodeSummaries.Clear();
            foreach (var node in _graph.Nodes)
                NodeSummaries.Add(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.NodeSummary", "{0,-10} {1,-16} {2} {3}"), node.Kind, node.IpAddress, node.Reachable ? LocalizationService.Get("Str.Vm.Topology.Online", "online") : LocalizationService.Get("Str.Vm.Topology.Offline", "offline"), node.Label));
            GraphReady?.Invoke(this, _graph);
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.Built",
                "Topology built: {0} node(s), {1} link(s). Drag nodes, zoom with the wheel; green = ok, yellow = slow, red = down/critical."),
                _graph.Nodes.Count, _graph.Edges.Count);
            if (IsLive) { _liveTimer.Start(); _rediscoveryTimer.Start(); } // restart the cycle after a manual rebuild
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DiscoveryFailed",
                "Discovery failed: {0}"), ex.Message);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DiscoveryFailedToast",
                "Topology discovery failed: {0}"), ex.Message), "Warning");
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
            _probeCancellation?.Cancel();
            IsLive = false;
            StatusText = LocalizationService.Get("Str.Vm.Topology.LiveStopped", "Live node status stopped.");
        }
        else
        {
            if (_graph is null)
            {
                _notifier.ShowToast(LocalizationService.Get("Str.Vm.Topology.DiscoverFirst",
                    "Run a discovery first, then enable live status."), "Warning");
                return;
            }
            IsLive = true;
            _liveTimer.Start();
            _rediscoveryTimer.Start();
            StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.LiveRunning",
                "Live node status running — every node is pinged every 5 seconds, and the LAN is re-discovered every {0} seconds."),
                Math.Clamp(_settings.Current.TopologyRediscoverySeconds, 30, 3600));
            _ = ProbeNodesAsync();
        }
    }

    private async Task ProbeNodesAsync()
    {
        if (_probing || _graph is null || _disposed) return;
        _probing = true;
        var cts = new CancellationTokenSource();
        _probeCancellation = cts;
        try
        {
            var timeout = Math.Max(_settings.Current.PingTimeoutMs, 800);
            // Probe first, update the UI once: a single batched dispatcher hop per
            // cycle instead of one synchronous Invoke per node. (The per-node
            // "Probing …" status line goes away; the final summary line is kept.)
            // v2.5 audit fix: bounded parallelism (16 concurrent pings)
            // instead of sequential probing — a full /24 at >=800 ms per dead
            // host took minutes, so the 5 s live cycle could never keep up.
            var nodes = _graph.Nodes.Where(n => n.Kind != "Local").ToList();
            var probed = new (TopologyNode Node, double? Ms)[nodes.Count];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, nodes.Count),
                new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cts.Token },
                async (index, _) =>
                {
                    probed[index] = (nodes[index], await PingLatencyAsync(nodes[index].IpAddress, timeout));
                });
            var results = probed.ToList();
            if (cts.IsCancellationRequested || _disposed) return;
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
                            NodeSummaries[i] = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.NodeSummary", "{0,-10} {1,-16} {2} {3}"), node.Kind, node.IpAddress, ms is not null ? LocalizationService.Get("Str.Vm.Topology.Online", "online") : LocalizationService.Get("Str.Vm.Topology.Offline", "offline"), node.Label);
                }
                StatusText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.LiveUpdated",
                    "Live status updated at {0} — colors reflect the latest probe."), DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture));
            });
        }
        catch (OperationCanceledException)
        {
            // Live mode stopped or the view model was disposed mid-cycle.
        }
        catch (Exception ex)
        {
            // A failed background probe must never surface as an unhandled
            // error — but it is no longer fully silent either (v2.5 audit):
            // the failure goes to the diagnostics log, throttled.
            LogProbeFailure(ex);
        }
        finally
        {
            _probing = false;
            if (ReferenceEquals(_probeCancellation, cts)) _probeCancellation = null;
            cts.Dispose();
        }
    }

    private void LogProbeFailure(Exception ex)
    {
        // Throttled: log the first failure and every 20th after it, so a
        // persistently broken probe path stays visible without flooding.
        if (Interlocked.Increment(ref _probeFailureCount) % 20 == 1)
        {
            _diagnostics?.Add(DiagnosticsCategories.Topology,
                $"Topology probe cycle failed: {ex.GetType().Name}: {ex.Message}");
        }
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
        SelectedNodeDetails = node.Label
            + "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailIp", "IP: {0}"), node.IpAddress)
            + "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailType", "Type: {0}"), node.Kind)
            + "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailStatus", "Status: {0}"), node.Reachable ? LocalizationService.Get("Str.Vm.Topology.DetailOnlineMeasured", "online (measured)") : LocalizationService.Get("Str.Vm.Topology.DetailOfflineUnverified", "offline / not verified"))
            + "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailHealth", "Health: {0}"), node.Health)
            + (node.MacAddress is null ? "" : "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailMac", "MAC: {0}"), node.MacAddress))
            + (node.MacAddress is null ? "" : "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailVendor", "Vendor: {0}"), Network.MacVendorService.Lookup(node.MacAddress).Vendor ?? LocalizationService.Get("Str.Vm.Topology.DetailUnknownVendor", "unknown")))
            + (node.LatencyMs.HasValue ? "\n" + string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DetailLatency", "Latency: {0:F1} ms"), node.LatencyMs.Value) : "");
    }

    /// <summary>Freezes the current graph as a stored topology snapshot (v2.2.0).</summary>
    [RelayCommand]
    private async Task SaveSnapshotAsync()
    {
        if (_graph is null)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Topology.NoGraph",
                "Discover the network first, then save a snapshot."), "Warning");
            return;
        }
        if (_snapshotStore is null)
        {
            SnapshotDiffText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.SaveFailed",
                "Could not save the topology snapshot: {0}"), LocalizationService.Get("Str.Vm.Topology.StorageUnavailable", "snapshot storage is unavailable"));
            return;
        }
        try
        {
            var taken = DateTimeOffset.UtcNow;
            await _snapshotStore.SaveTopologySnapshotAsync(_graph, taken);
            SnapshotDiffText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.Saved",
                "Topology snapshot saved ({0} node(s))."), _graph.Nodes.Count);
            _diagnostics?.Add(DiagnosticsCategories.Topology,
                $"Topology snapshot saved ({_graph.Nodes.Count} node(s)).");
            _notifier.SetStatus(SnapshotDiffText);
        }
        catch (Exception ex)
        {
            SnapshotDiffText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.SaveFailed",
                "Could not save the topology snapshot: {0}"), ex.Message);
            _diagnostics?.Add(DiagnosticsCategories.Topology, "Topology snapshot save failed: " + ex.Message);
        }
    }

    /// <summary>Diffs the latest stored snapshot against a fresh build of the
    /// current graph (v2.2.0) and shows a plain-text summary in the page.</summary>
    [RelayCommand]
    private async Task CompareWithCurrentAsync()
    {
        if (_graph is null)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Topology.NoGraph",
                "Discover the network first, then save a snapshot."), "Warning");
            return;
        }
        if (_snapshotStore is null)
        {
            SnapshotDiffText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.CompareFailed",
                "Topology comparison failed: {0}"), LocalizationService.Get("Str.Vm.Topology.StorageUnavailable", "snapshot storage is unavailable"));
            return;
        }
        try
        {
            var record = await _snapshotStore.LoadLatestTopologySnapshotAsync();
            var savedGraph = record?.DeserializeGraph();
            if (record is null || savedGraph is null)
            {
                SnapshotDiffText = LocalizationService.Get("Str.Vm.Topology.NoSnapshot",
                    "No saved topology snapshot to compare against.");
                return;
            }
            var diff = TopologyDiffer.Compare(
                new TopologySnapshot(savedGraph, record.TakenUtc),
                new TopologySnapshot(_graph, DateTimeOffset.UtcNow));
            if (diff.IsEmpty)
            {
                SnapshotDiffText = LocalizationService.Get("Str.Vm.Topology.NoChanges",
                    "No changes since the saved snapshot.");
            }
            else
            {
                var lines = new List<string>
                {
                    string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.DiffSummary",
                        "Compared with the snapshot saved at {0}: {1} added, {2} removed, {3} changed."),
                        record.TakenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
                        diff.Added.Count, diff.Removed.Count, diff.Changed.Count)
                };
                lines.AddRange(diff.Added.Select(a => "+ " + a));
                lines.AddRange(diff.Removed.Select(r => "- " + r));
                lines.AddRange(diff.Changed.Select(c => "~ " + c));
                SnapshotDiffText = string.Join(Environment.NewLine, lines);
            }
            _diagnostics?.Add(DiagnosticsCategories.Topology, "Topology comparison: " +
                (diff.IsEmpty ? "no changes." : $"{diff.Added.Count} added, {diff.Removed.Count} removed, {diff.Changed.Count} changed."));
        }
        catch (Exception ex)
        {
            SnapshotDiffText = string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.CompareFailed",
                "Topology comparison failed: {0}"), ex.Message);
            _diagnostics?.Add(DiagnosticsCategories.Topology, "Topology comparison failed: " + ex.Message);
        }
    }

    /// <summary>Saves the topology (JSON) and map (PNG, when available) into Exports/Test_…/Topology/.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (_graph is null)
        {
            _notifier.ShowToast(LocalizationService.Get("Str.Vm.Topology.ExportFirst",
                "Discover the network first, then export."), "Warning");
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
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(payload, IndentedJsonOptions));
            OutputPaths.WriteRunManifest(run, "Network topology (Topology section)", AppVersion.Value);
            TopologyExportRequested?.Invoke(this, run);
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Topology.Exported",
                "Topology exported: {0}"), OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory)), "Good");
        }
        catch (Exception ex)
        {
            _notifier.ShowToast(string.Format(CultureInfo.CurrentCulture, LocalizationService.Get("Str.Vm.Monitoring.ExportFailed",
                "Export failed: {0}"), ex.Message), "Critical");
        }
    }

    /// <summary>Raised so the page can render the topology PNG into the export run folder.</summary>
    public event EventHandler<string>? TopologyExportRequested;
}
