using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>One row of the live packet list: the decoded packet plus the
/// process name attributed at snapshot-refresh time (the aggregator's
/// attribution is not carried on <see cref="DecodedPacket"/> itself).</summary>
public sealed record PacketRow(DecodedPacket Packet, string? ProcessName)
{
    public string TimeText => Packet.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);
    public string SourceText => FormatEndpoint(Packet.SourceAddress, Packet.SourcePort);
    public string DestinationText => FormatEndpoint(Packet.DestinationAddress, Packet.DestinationPort);
    public string ProtocolText => Packet.Protocol.ToString();
    public int Length => Packet.Length;
    public string ProcessText => ProcessName ?? "";

    private static string FormatEndpoint(string address, int? port) =>
        port is { } p ? string.Format(CultureInfo.CurrentCulture, "{0}:{1}", address, p) : address;
}

/// <summary>Flattened top-destination row for the grid (enrichment applied).</summary>
public sealed record EnrichedDestinationRow(string Address, string HostName, string Country,
    string Organization, long Bytes, long Packets);

/// <summary>
/// Live Traffic Inspector (v2.4.0 Phase 1): owns the singleton
/// <see cref="LiveCaptureService"/>, a 500 ms packet-list timer and a 1 s
/// chart/aggregation timer. All per-packet work stays in the engine; the UI
/// only ever reads snapshots. Capture and GeoIP failures surface in
/// <see cref="StatusText"/> / <see cref="GeoIpStatusText"/> — never silently.
/// </summary>
public sealed partial class TrafficInspectorViewModel : ObservableObject, IDisposable
{
    private readonly LiveCaptureService _capture;
    private readonly IUiNotifier _notifier;
    private readonly DispatcherTimer _packetTimer;
    private readonly DispatcherTimer _chartTimer;
    private readonly CancellationTokenSource _geoCancellation = new();
    private readonly Dictionary<string, Queue<TimePoint>> _processHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _previousProcessTotals = new(StringComparer.OrdinalIgnoreCase);
    private LocalGeoIpDatabase? _geoDatabase;
    private DestinationEnricher _enricher;
    private bool _operationInFlight;
    private bool _enriching;
    private bool _disposed;

    public TrafficInspectorViewModel(LiveCaptureService capture, IUiNotifier notifier)
    {
        _capture = capture;
        _notifier = notifier;
        _geoDatabase = new LocalGeoIpDatabase(GeoIpDirectory);
        _enricher = new DestinationEnricher(_geoDatabase);
        _geoIpStatusText = _geoDatabase.IsAvailable
            ? L("Str.Vm.Traffic.GeoIpReady", "GeoIP: DB-IP databases ready — destinations are enriched locally.")
            : L("Str.Vm.Traffic.GeoIpPending", "GeoIP: databases not downloaded yet — destinations show without country/organization.");
        _packetTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _packetTimer.Tick += OnPacketTick;
        _chartTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _chartTimer.Tick += OnChartTick;
    }

    private static string L(string key, string fallback) => LocalizationService.Get(key, fallback);

    /// <summary>GeoIP database folder (DB-IP lite .mmdb files), under the
    /// per-user local app-data folder for this app.</summary>
    public static string GeoIpDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetworkDiagnosticSuiteProfessional", "geoip");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _interfaceText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isRunning;

    /// <summary>Freezes the packet-list refresh only; capture keeps running.</summary>
    [ObservableProperty] private bool _isPaused;

    [ObservableProperty] private string _statusText = L("Str.Vm.Traffic.InitialStatus",
        "Enter an interface IP or name (empty = first device) and press Start.");

    [ObservableProperty] private string _geoIpStatusText;

    [ObservableProperty] private int _packetCount;
    [ObservableProperty] private long _droppedCount;
    [ObservableProperty] private PacketRow? _selectedPacket;
    [ObservableProperty] private string _selectedPacketSummary = "";

    /// <summary>Incremented on every 1 s chart sample; the page re-renders its charts when it changes.</summary>
    [ObservableProperty] private long _chartTick;

    public ObservableCollection<PacketRow> Packets { get; } = [];
    public ObservableCollection<PacketField> DetailFields { get; } = [];
    public ObservableCollection<ProcessTrafficRow> Processes { get; } = [];
    public ObservableCollection<ProtocolShareRow> ProtocolShare { get; } = [];
    public ObservableCollection<EnrichedDestinationRow> EnrichedDestinations { get; } = [];

    /// <summary>Latest 60 s throughput buckets (per-second in/out bytes), oldest first.</summary>
    public IReadOnlyList<ThroughputBucket> Throughput { get; private set; } = [];

    /// <summary>Per-process byte-rate series for the top 5 processes (bytes/s, capped at 60 points each).</summary>
    public IReadOnlyList<TimeSeries> ProcessSeries { get; private set; } = [];

    /// <summary>Protocol share as chart bars (label → bytes).</summary>
    public IReadOnlyList<(string Label, double Value)> ProtocolBars { get; private set; } = [];

    /// <summary>Top destinations as chart bars (label → bytes).</summary>
    public IReadOnlyList<(string Label, double Value)> DestinationBars { get; private set; } = [];

    private bool CanStart() => !IsRunning && !_operationInFlight;
    private bool CanStop() => IsRunning && !_operationInFlight;

    partial void OnSelectedPacketChanged(PacketRow? value)
    {
        DetailFields.Clear();
        if (value is null)
        {
            SelectedPacketSummary = "";
            return;
        }
        foreach (var field in value.Packet.Details) DetailFields.Add(field);
        SelectedPacketSummary = string.Format(CultureInfo.CurrentCulture,
            L("Str.Vm.Traffic.SelectedSummary", "{0} · {1} → {2} · {3} · {4} bytes"),
            value.TimeText, value.SourceText, value.DestinationText, value.ProtocolText, value.Length);
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (IsRunning || _operationInFlight) return;
        _operationInFlight = true;
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        StatusText = L("Str.Vm.Traffic.Starting", "Starting live capture…");
        try
        {
            await _capture.StartAsync(ResolveInterface());
            IsRunning = _capture.IsRunning;
            if (IsRunning)
            {
                _packetTimer.Start();
                _chartTimer.Start();
                UpdateStatusFromCapture();
                _notifier.SetStatus(StatusText);
                // GeoIP databases download in the background (first use only);
                // capture does not wait for them.
                _ = EnsureGeoIpAsync();
            }
            else
            {
                StatusText = string.Format(CultureInfo.CurrentCulture,
                    L("Str.Vm.Traffic.Failed", "Live capture failed: {0}"),
                    _capture.LastError ?? L("Str.Vm.Traffic.UnknownError", "unknown error"));
                _notifier.ShowToast(StatusText, "Warning");
            }
        }
        catch (Exception ex)
        {
            // LiveCaptureService.StartAsync only throws for a blank interface
            // argument; ResolveInterface never returns one, but a failure here
            // must still surface instead of faulting the command.
            IsRunning = false;
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.Failed", "Live capture failed: {0}"), ex.Message);
            _notifier.ShowToast(StatusText, "Warning");
        }
        finally
        {
            _operationInFlight = false;
            StartCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        if (!IsRunning || _operationInFlight) return;
        _operationInFlight = true;
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        try
        {
            await _capture.StopAsync();
        }
        finally
        {
            _packetTimer.Stop();
            _chartTimer.Stop();
            IsRunning = false;
            PacketCount = _capture.Buffer.Count;
            DroppedCount = _capture.Buffer.DroppedCount;
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.Stopped", "Capture stopped — {0} packet(s), {1} dropped."),
                PacketCount, DroppedCount);
            _notifier.SetStatus(StatusText);
            _operationInFlight = false;
            StartCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>The engine requires a non-blank interface string, so an empty
    /// input resolves to the first up, non-loopback IPv4 address (the SharpPcap
    /// backend matches devices by address; the raw-socket fallback binds it).</summary>
    private string ResolveInterface()
    {
        var text = (InterfaceText ?? "").Trim();
        if (text.Length > 0) return text;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        return ua.Address.ToString();
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Fall through to loopback: capture on loopback still works via SharpPcap.
        }
        return IPAddress.Loopback.ToString();
    }

    private async Task EnsureGeoIpAsync()
    {
        GeoIpStatusText = L("Str.Vm.Traffic.GeoIpLoading", "GeoIP: downloading the DB-IP databases (first use)…");
        try
        {
            var updater = new GeoIpDatabaseUpdater();
            var ok = await updater.EnsureDatabasesAsync(GeoIpDirectory, _geoCancellation.Token);
            if (ok)
            {
                var database = new LocalGeoIpDatabase(GeoIpDirectory);
                var old = _geoDatabase;
                _geoDatabase = database;
                _enricher = new DestinationEnricher(database);
                old?.Dispose();
                GeoIpStatusText = L("Str.Vm.Traffic.GeoIpReady",
                    "GeoIP: DB-IP databases ready — destinations are enriched locally.");
            }
            else
            {
                GeoIpStatusText = string.Format(CultureInfo.CurrentCulture,
                    L("Str.Vm.Traffic.GeoIpFailed", "GeoIP unavailable: {0}"),
                    updater.LastError ?? L("Str.Vm.Traffic.UnknownError", "unknown error"));
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown while downloading: nothing to report.
        }
        catch (Exception ex)
        {
            GeoIpStatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.GeoIpFailed", "GeoIP unavailable: {0}"), ex.Message);
        }
    }

    private void OnPacketTick(object? sender, EventArgs e)
    {
        if (!IsRunning) return;
        if (!_capture.IsRunning)
        {
            // The capture backend died on its own: reflect it, with its error.
            _packetTimer.Stop();
            _chartTimer.Stop();
            IsRunning = false;
            UpdateStatusFromCapture();
            return;
        }
        PacketCount = _capture.Buffer.Count;
        DroppedCount = _capture.Buffer.DroppedCount;
        UpdateStatusFromCapture();
        if (!IsPaused) RefreshPackets();
    }

    private void UpdateStatusFromCapture()
    {
        StatusText = _capture.LastError is { } error
            ? string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.Failed", "Live capture failed: {0}"), error)
            : string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.Running", "Capturing via {0} — {1} packet(s), {2} dropped."),
                _capture.BackendUsed ?? "None", _capture.Buffer.Count, _capture.Buffer.DroppedCount);
    }

    private void RefreshPackets()
    {
        var snapshot = _capture.Buffer.Snapshot(500);
        // Newest-first: an unchanged head + count means an unchanged list.
        if (Packets.Count == snapshot.Count &&
            (snapshot.Count == 0 || ReferenceEquals(Packets[0].Packet, snapshot[0])))
            return;
        Packets.Clear();
        foreach (var packet in snapshot)
        {
            string? processName = null;
            if (_capture.Attribution.TryGetProcess(packet, out var pid, out var name))
                processName = name ?? string.Format(CultureInfo.CurrentCulture, "PID {0}", pid);
            Packets.Add(new PacketRow(packet, processName));
        }
    }

    private async void OnChartTick(object? sender, EventArgs e)
    {
        if (!IsRunning) return;
        var aggregator = _capture.Aggregator;
        Throughput = aggregator.ThroughputSeries(60);

        var processes = aggregator.ProcessTraffic();
        Processes.Clear();
        foreach (var row in processes) Processes.Add(row);
        UpdateProcessSeries(processes);

        var share = aggregator.ProtocolShare();
        ProtocolShare.Clear();
        foreach (var row in share) ProtocolShare.Add(row);
        ProtocolBars = [.. share.Select(r => (r.Protocol.ToString(), (double)r.Bytes))];

        var tops = aggregator.TopDestinations(10);
        DestinationBars = [.. tops.Select(r => (r.DestinationAddress, (double)r.Bytes))];

        ChartTick++;
        await RefreshEnrichmentAsync(tops);
    }

    private void UpdateProcessSeries(IReadOnlyList<ProcessTrafficRow> processes)
    {
        var now = DateTimeOffset.UtcNow;
        var liveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in processes)
        {
            liveNames.Add(row.ProcessName);
            var rate = _previousProcessTotals.TryGetValue(row.ProcessName, out var previous)
                ? Math.Max(0, row.TotalBytes - previous)
                : 0;
            _previousProcessTotals[row.ProcessName] = row.TotalBytes;
            if (!_processHistory.TryGetValue(row.ProcessName, out var queue))
            {
                queue = new Queue<TimePoint>();
                _processHistory[row.ProcessName] = queue;
            }
            queue.Enqueue(new TimePoint(now, rate));
            while (queue.Count > 60) queue.Dequeue();
        }
        foreach (var name in _processHistory.Keys.Where(k => !liveNames.Contains(k)).ToList())
        {
            _processHistory.Remove(name);
            _previousProcessTotals.Remove(name);
        }
        ProcessSeries = [.. processes.Take(5)
            .Where(r => _processHistory.ContainsKey(r.ProcessName))
            .Select(r => new TimeSeries(r.ProcessName, [.. _processHistory[r.ProcessName]]))];
    }

    private async Task RefreshEnrichmentAsync(IReadOnlyList<DestinationRow> tops)
    {
        if (_enriching) return;
        if (tops.Count == 0)
        {
            EnrichedDestinations.Clear();
            return;
        }
        _enriching = true;
        try
        {
            var enricher = _enricher;
            var rows = new List<EnrichedDestinationRow>(tops.Count);
            foreach (var top in tops)
            {
                var enriched = await enricher.EnrichAsync(top);
                rows.Add(new EnrichedDestinationRow(
                    enriched.Destination.DestinationAddress,
                    enriched.HostName ?? "",
                    enriched.GeoIp?.CountryName ?? enriched.GeoIp?.CountryCode ?? "",
                    enriched.GeoIp?.Organization ?? "",
                    enriched.Destination.Bytes,
                    enriched.Destination.Packets));
            }
            EnrichedDestinations.Clear();
            foreach (var row in rows) EnrichedDestinations.Add(row);
        }
        catch (Exception ex)
        {
            // Enrichment is display-only, but its failure is still surfaced.
            GeoIpStatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.GeoIpFailed", "GeoIP unavailable: {0}"), ex.Message);
        }
        finally
        {
            _enriching = false;
        }
    }

    // v2.4.0: the view model owns the capture service, its timers and the
    // GeoIP database. It is a DI singleton, so the container disposes it at
    // shutdown; an in-flight GeoIP download is cancelled first.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _packetTimer.Stop();
        _chartTimer.Stop();
        _packetTimer.Tick -= OnPacketTick;
        _chartTimer.Tick -= OnChartTick;
        _geoCancellation.Cancel();
        _geoCancellation.Dispose();
        _geoDatabase?.Dispose();
        _capture.Dispose();
        GC.SuppressFinalize(this);
    }
}
