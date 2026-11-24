using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.GUI.Services;
using NetworkDiagnostic.Network;
using NetworkDiagnostic.Visualization.Controls;

namespace NetworkDiagnostic.GUI.ViewModels;

/// <summary>One row of the live packet list: the decoded packet plus the
/// process name attributed at snapshot-refresh time (the aggregator's
/// attribution is not carried on <see cref="DecodedPacket"/> itself).
/// The process name is observable so a row kept across refreshes can gain
/// its attribution when the connection table catches up.</summary>
public sealed partial class PacketRow : ObservableObject
{
    public PacketRow(DecodedPacket packet, string? processName)
    {
        Packet = packet;
        _processName = processName;
    }

    public DecodedPacket Packet { get; }

    [ObservableProperty] private string? _processName;

    public string TimeText => Packet.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);
    public string SourceText => FormatEndpoint(Packet.SourceAddress, Packet.SourcePort);
    public string DestinationText => FormatEndpoint(Packet.DestinationAddress, Packet.DestinationPort);
    public string ProtocolText => Packet.Protocol.ToString();
    public int Length => Packet.Length;
    public string ProcessText => ProcessName ?? "";

    partial void OnProcessNameChanged(string? value) => OnPropertyChanged(nameof(ProcessText));

    private static string FormatEndpoint(string address, int? port) =>
        port is { } p ? string.Format(CultureInfo.CurrentCulture, "{0}:{1}", address, p) : address;
}

/// <summary>Flattened top-destination row for the grid (enrichment applied).</summary>
public sealed record EnrichedDestinationRow(string Address, string HostName, string Country,
    string Organization, long Bytes, long Packets);

/// <summary>
/// Live Traffic Inspector (v2.4.0 Phase 1, completed in v2.5.0): owns the
/// singleton <see cref="LiveCaptureService"/>, a 500 ms packet-list timer
/// and a 1 s chart/aggregation timer. All per-packet work stays in the
/// engine; the UI only ever reads snapshots. Capture and GeoIP failures
/// surface as plain localized messages in <see cref="StatusText"/> /
/// <see cref="GeoIpStatusText"/>; the technical detail is recorded in the
/// diagnostics log — never dumped into the UI (v2.5.0 Phase 1 cleanup).
/// </summary>
public sealed partial class TrafficInspectorViewModel : ObservableObject, IDisposable
{
    private const int SnapshotWindow = 2000; // packets considered per refresh (filter input)
    private const int MaxRows = 500;         // rows kept in the visible list

    private readonly LiveCaptureService _capture;
    private readonly IUiNotifier _notifier;
    private readonly AppDiagnosticsLog _diagnostics;
    private readonly ISettingsService _settings;
    private readonly DispatcherTimer _packetTimer;
    private readonly DispatcherTimer _chartTimer;
    private readonly CancellationTokenSource _geoCancellation = new();
    private readonly Dictionary<string, Queue<TimePoint>> _processHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _previousProcessTotals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<DecodedPacket, PacketRow> _rowCache = new(ReferenceEqualityComparer.Instance);
    private LocalGeoIpDatabase? _geoDatabase;
    private DestinationEnricher _enricher;
    private bool _operationInFlight;
    private bool _enriching;
    private bool _disposed;
    private string? _lastLoggedCaptureDetail;
    private string _allProcessesLabel = "";

    public TrafficInspectorViewModel(LiveCaptureService capture, IUiNotifier notifier,
        AppDiagnosticsLog diagnostics, ISettingsService settings)
    {
        _capture = capture;
        _notifier = notifier;
        _diagnostics = diagnostics;
        _settings = settings;
        _geoDatabase = new LocalGeoIpDatabase(GeoIpDirectory);
        _enricher = new DestinationEnricher(_geoDatabase);
        _geoIpStatusText = _geoDatabase.IsAvailable
            ? L("Str.Vm.Traffic.GeoIpReady", "GeoIP: DB-IP databases ready — destinations are enriched locally.")
            : L("Str.Vm.Traffic.GeoIpPending", "GeoIP: databases not downloaded yet — destinations show without country/organization.");
        _packetTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _packetTimer.Tick += OnPacketTick;
        _chartTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _chartTimer.Tick += OnChartTick;

        _allProcessesLabel = L("Str.Traffic.AllProcesses", "All processes");
        ProcessFilterOptions.Add(_allProcessesLabel);
        _selectedProcessFilter = _allProcessesLabel;
        ProtocolFilterOptions.Add(L("Str.Traffic.AllProtocols", "All protocols"));
        foreach (var protocol in Enum.GetValues<TrafficProtocol>()) ProtocolFilterOptions.Add(protocol.ToString());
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

    /// <summary>Freezes the whole Inspector display (packet list, counters and
    /// charts). Capture keeps running in the background; the ring buffer keeps
    /// filling, so resuming shows the traffic captured while paused.</summary>
    [ObservableProperty] private bool _isPaused;

    [ObservableProperty] private string _statusText = L("Str.Vm.Traffic.InitialStatus",
        "Enter an interface IP or name (empty = first device) and press Start.");

    [ObservableProperty] private string _geoIpStatusText;

    [ObservableProperty] private int _packetCount;
    [ObservableProperty] private long _droppedCount;
    [ObservableProperty] private PacketRow? _selectedPacket;
    [ObservableProperty] private string _selectedPacketSummary = "";
    [ObservableProperty] private string _filterSummary = "";

    /// <summary>Index into <see cref="ProtocolFilterOptions"/>; 0 = all protocols.</summary>
    [ObservableProperty] private int _selectedProtocolFilterIndex;

    /// <summary>Selected process filter; the "All processes" label = no filter.</summary>
    [ObservableProperty] private string _selectedProcessFilter;

    /// <summary>Free-text filter matched against source/destination addresses.</summary>
    [ObservableProperty] private string _addressFilterText = "";

    /// <summary>Incremented on every 1 s chart sample; the page re-renders its charts when it changes.</summary>
    [ObservableProperty] private long _chartTick;

    public ObservableCollection<PacketRow> Packets { get; } = [];
    public ObservableCollection<PacketField> DetailFields { get; } = [];
    public ObservableCollection<ProcessTrafficRow> Processes { get; } = [];
    public ObservableCollection<ProtocolShareRow> ProtocolShare { get; } = [];
    public ObservableCollection<EnrichedDestinationRow> EnrichedDestinations { get; } = [];

    /// <summary>Protocol filter choices: "All protocols" followed by the protocol names.</summary>
    public ObservableCollection<string> ProtocolFilterOptions { get; } = [];

    /// <summary>Process filter choices: "All processes" followed by the live process names.</summary>
    public ObservableCollection<string> ProcessFilterOptions { get; } = [];

    /// <summary>Latest 60 s throughput buckets (per-second in/out bytes), oldest first.</summary>
    public IReadOnlyList<ThroughputBucket> Throughput { get; private set; } = [];

    /// <summary>Per-process byte-rate series for the top 5 processes (bytes/s, capped at 60 points each).</summary>
    public IReadOnlyList<TimeSeries> ProcessSeries { get; private set; } = [];

    /// <summary>Protocol share as chart bars (label → bytes).</summary>
    public IReadOnlyList<(string Label, double Value)> ProtocolBars { get; private set; } = [];

    /// <summary>Top destinations as chart bars (label → bytes).</summary>
    public IReadOnlyList<(string Label, double Value)> DestinationBars { get; private set; } = [];

    private TrafficProtocol? ProtocolFilter =>
        SelectedProtocolFilterIndex <= 0 ? null : Enum.GetValues<TrafficProtocol>()[SelectedProtocolFilterIndex - 1];

    private string? ProcessFilter =>
        string.IsNullOrWhiteSpace(SelectedProcessFilter) ||
        string.Equals(SelectedProcessFilter, _allProcessesLabel, StringComparison.Ordinal)
            ? null
            : SelectedProcessFilter;

    private bool CanStart() => !IsRunning && !_operationInFlight;
    private bool CanStop() => IsRunning && !_operationInFlight;
    private bool CanExportCsv() => Packets.Count > 0;

    partial void OnSelectedProtocolFilterIndexChanged(int value) { if (IsRunning && !IsPaused) RefreshPackets(); }
    partial void OnSelectedProcessFilterChanged(string value) { if (IsRunning && !IsPaused) RefreshPackets(); }
    partial void OnAddressFilterTextChanged(string value) { if (IsRunning && !IsPaused) RefreshPackets(); }

    partial void OnSelectedPacketChanged(PacketRow? value)
    {
        DetailFields.Clear();
        if (value is null)
        {
            SelectedPacketSummary = "";
            return;
        }
        foreach (var field in value.Packet.Details) DetailFields.Add(field);

        // v2.5.0 Phase 2: the pane also carries the attributed process and
        // the GeoIP country/organization of the remote side.
        if (_capture.Attribution.TryGetProcess(value.Packet, out var pid, out var name))
        {
            DetailFields.Add(new PacketField("Process.Name", name ?? string.Format(
                CultureInfo.CurrentCulture, "PID {0}", pid)));
            DetailFields.Add(new PacketField("Process.Id", pid.ToString(CultureInfo.InvariantCulture)));
        }
        else if (!string.IsNullOrWhiteSpace(value.ProcessName))
        {
            DetailFields.Add(new PacketField("Process.Name", value.ProcessName));
        }
        var remoteIp = value.Packet.IsOutbound ? value.Packet.DestinationIp : value.Packet.SourceIp;
        var geo = remoteIp is not null && _geoDatabase is not null ? _geoDatabase.Lookup(remoteIp) : null;
        if (geo is not null)
        {
            if (!string.IsNullOrWhiteSpace(geo.CountryName) || !string.IsNullOrWhiteSpace(geo.CountryCode))
            {
                DetailFields.Add(new PacketField("GeoIp.Country",
                    string.IsNullOrWhiteSpace(geo.CountryName) ? geo.CountryCode! : geo.CountryName!));
            }
            if (!string.IsNullOrWhiteSpace(geo.Organization))
            {
                DetailFields.Add(new PacketField("GeoIp.Organization", geo.Organization!));
            }
        }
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
                StatusText = CaptureFailureText(_capture.FailureKind);
                LogCaptureDetail();
                _notifier.ShowToast(StatusText, "Warning");
            }
        }
        catch (Exception ex)
        {
            // LiveCaptureService.StartAsync only throws for a blank interface
            // argument; ResolveInterface never returns one, but a failure here
            // must still surface instead of faulting the command.
            IsRunning = false;
            StatusText = CaptureFailureText(CaptureFailureKind.BackendError);
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"Capture start faulted: {ex.GetType().Name}: {ex.Message}");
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
        catch (Exception ex)
        {
            // Mirror StartAsync: a stop failure is surfaced, never faulted
            // into the dispatcher (v2.5 audit fix).
            StatusText = CaptureFailureText(CaptureFailureKind.BackendError);
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"Capture stop faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
        }
        finally
        {
            _packetTimer.Stop();
            _chartTimer.Stop();
            IsRunning = false;
            PacketCount = _capture.Buffer.Count;
            DroppedCount = _capture.Buffer.DroppedCount;
            if (StatusText != CaptureFailureText(CaptureFailureKind.BackendError))
            {
                StatusText = string.Format(CultureInfo.CurrentCulture,
                    L("Str.Vm.Traffic.Stopped", "Capture stopped — {0} packet(s), {1} dropped."),
                    PacketCount, DroppedCount);
            }
            _notifier.SetStatus(StatusText);
            _operationInFlight = false;
            StartCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportCsv))]
    private async Task ExportCsvAsync()
    {
        try
        {
            var rows = Packets
                .Select(r => new PacketExportRow(r.Packet, r.ProcessName))
                .ToList();
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var section = OutputPaths.EnsureSection(run, ExportSection.Network);
            var path = Path.Combine(section, "traffic-packets.csv");
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream))
            {
                PacketCsvExporter.WriteTo(writer, rows);
            }
            OutputPaths.WriteRunManifest(run, "Traffic Inspector packet export (Network section)", AppVersion.Value);
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.CsvExported", "Exported {0} packet(s) to Exports/{1}."),
                rows.Count, OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory));
            _notifier.ShowToast(StatusText, "Good");
        }
        catch (Exception ex)
        {
            StatusText = L("Str.Vm.Traffic.CsvFailed", "The CSV export failed.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"CSV export faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
        }
    }

    /// <summary>Plain, localized user-facing text for a capture failure kind.
    /// Technical detail never reaches this string (v2.5.0 Phase 1 cleanup:
    /// the 2.4.0 message duplicated the "Live capture failed" prefix and
    /// embedded raw exception text).</summary>
    private static string CaptureFailureText(CaptureFailureKind kind) => kind switch
    {
        CaptureFailureKind.DriverMissing => L("Str.Vm.Traffic.ErrDriverMissing",
            "Live capture could not start: the capture driver (Npcap) is not installed. Install Npcap and try again."),
        CaptureFailureKind.NoDevices => L("Str.Vm.Traffic.ErrNoDevices",
            "Live capture could not start: no capture devices were found. Check that Npcap is installed and running."),
        CaptureFailureKind.InterfaceNotFound or CaptureFailureKind.InvalidInterface => L("Str.Vm.Traffic.ErrInterface",
            "Live capture could not start: the interface could not be used and no working adapter was found."),
        CaptureFailureKind.ElevationRequired => L("Str.Vm.Traffic.ErrElevation",
            "Live capture could not start: the fallback capture path needs administrator rights. Run the app as administrator, or install Npcap."),
        CaptureFailureKind.UnsupportedPlatform => L("Str.Vm.Traffic.ErrPlatform",
            "Live capture is not supported on this system."),
        _ => L("Str.Vm.Traffic.ErrGeneric", "Live capture could not be started."),
    };

    /// <summary>Plain, localized user-facing text for a GeoIP download failure kind.</summary>
    private static string GeoIpFailureText(GeoIpDownloadFailureKind kind) => kind switch
    {
        GeoIpDownloadFailureKind.NetworkError => L("Str.Vm.Traffic.GeoErrNetwork",
            "GeoIP database could not be downloaded — check the internet connection. Destinations show without country/organization."),
        GeoIpDownloadFailureKind.HttpError => L("Str.Vm.Traffic.GeoErrHttp",
            "GeoIP database download was refused by the server. Destinations show without country/organization."),
        GeoIpDownloadFailureKind.DatabaseNotFound => L("Str.Vm.Traffic.GeoErrNotFound",
            "The GeoIP database is not available for download right now. Destinations show without country/organization."),
        GeoIpDownloadFailureKind.IoError => L("Str.Vm.Traffic.GeoErrIo",
            "The GeoIP database could not be saved on this PC. Destinations show without country/organization."),
        _ => L("Str.Vm.Traffic.GeoErrGeneric",
            "GeoIP database is unavailable. Destinations show without country/organization."),
    };

    private void LogCaptureDetail()
    {
        var detail = _capture.LastErrorDetail;
        if (string.IsNullOrWhiteSpace(detail) || detail == _lastLoggedCaptureDetail) return;
        _lastLoggedCaptureDetail = detail;
        _diagnostics.Add(DiagnosticsCategories.Traffic,
            $"Capture failure ({_capture.FailureKind}): {detail}");
    }

    /// <summary>The engine requires a non-blank interface string, so an empty
    /// input resolves to the first up, non-loopback IPv4 address (the SharpPcap
    /// backend matches devices by address; the raw-socket fallback binds it).
    /// A non-empty but unusable value is passed through: the engine now
    /// auto-selects the active adapter instead of failing (v2.5.0 Phase 1).</summary>
    private string ResolveInterface()
    {
        var text = (InterfaceText ?? "").Trim();
        return text.Length > 0 ? text : LiveCaptureService.ResolveDefaultInterface();
    }

    private async Task EnsureGeoIpAsync()
    {
        GeoIpStatusText = L("Str.Vm.Traffic.GeoIpLoading", "GeoIP: downloading the DB-IP databases (first use)…");
        try
        {
            var updater = new GeoIpDatabaseUpdater();
            var ok = await updater.EnsureDatabasesAsync(GeoIpDirectory, _geoCancellation.Token);
            if (_disposed) return; // v2.5 audit: never swap in a database after disposal.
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
            else if (updater.FailureKind != GeoIpDownloadFailureKind.Cancelled)
            {
                GeoIpStatusText = GeoIpFailureText(updater.FailureKind);
                _diagnostics.Add(DiagnosticsCategories.Traffic,
                    $"GeoIP download failed ({updater.FailureKind}): {updater.LastError}");
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown while downloading: nothing to report.
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            GeoIpStatusText = GeoIpFailureText(GeoIpDownloadFailureKind.Unknown);
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"GeoIP update faulted: {ex.GetType().Name}: {ex.Message}");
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
        if (IsPaused) return; // display frozen; capture continues in the background
        PacketCount = _capture.Buffer.Count;
        DroppedCount = _capture.Buffer.DroppedCount;
        UpdateStatusFromCapture();
        RefreshPackets();
    }

    private void UpdateStatusFromCapture()
    {
        if (_capture.FailureKind != CaptureFailureKind.None && _capture.LastErrorDetail is not null)
        {
            StatusText = CaptureFailureText(_capture.FailureKind);
            LogCaptureDetail();
            return;
        }
        var text = string.Format(CultureInfo.CurrentCulture,
            L("Str.Vm.Traffic.Running", "Capturing via {0} — {1} packet(s), {2} dropped."),
            _capture.BackendUsed ?? "None", _capture.Buffer.Count, _capture.Buffer.DroppedCount);
        if (_capture.InterfaceAutoSelected && _capture.ActiveInterface is { } active)
        {
            text += " " + string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.AutoSelectedNote",
                    "The interface value was not usable, so the active adapter ({0}) was selected automatically."),
                active);
        }
        StatusText = text;
    }

    private void RefreshPackets()
    {
        var snapshot = _capture.Buffer.Snapshot(SnapshotWindow);
        var protocol = ProtocolFilter;
        var process = ProcessFilter;
        var address = AddressFilterText;
        var filtering = PacketListFilter.AnyActive(protocol, process, address);

        var selectedReference = SelectedPacket?.Packet;
        var desired = new List<PacketRow>(MaxRows);
        var matched = 0;
        foreach (var packet in snapshot)
        {
            string? processName = null;
            if (_capture.Attribution.TryGetProcess(packet, out var pid, out var name))
                processName = name ?? string.Format(CultureInfo.CurrentCulture, "PID {0}", pid);
            if (filtering && !PacketListFilter.Matches(packet, processName, protocol, process, address)) continue;
            matched++;
            if (desired.Count >= MaxRows) continue;
            if (_rowCache.TryGetValue(packet, out var row))
            {
                // Attribution can arrive after the row first appeared.
                if (!string.Equals(row.ProcessName, processName, StringComparison.Ordinal)) row.ProcessName = processName;
            }
            else
            {
                row = new PacketRow(packet, processName);
                _rowCache[packet] = row;
            }
            desired.Add(row);
        }

        FilterSummary = filtering
            ? string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.FilterSummary", "{0} of {1} packets match the filters."), matched, snapshot.Count)
            : "";

        // Prune the row cache to the current snapshot window: rows are keyed
        // by packet reference and packets are unique per capture, so without
        // this the cache would grow for the whole session.
        if (_rowCache.Count > SnapshotWindow)
        {
            var live = new HashSet<DecodedPacket>(snapshot, ReferenceEqualityComparer.Instance);
            foreach (var key in _rowCache.Keys.Where(k => !live.Contains(k)).ToList())
            {
                _rowCache.Remove(key);
            }
        }

        // Unchanged head + count + selection means an unchanged list.
        if (Packets.Count == desired.Count &&
            (desired.Count == 0 || ReferenceEquals(Packets[0], desired[0])) &&
            (desired.Count == 0 || ReferenceEquals(Packets[^1], desired[^1])))
        {
            return;
        }

        Packets.Clear();
        foreach (var row in desired) Packets.Add(row);

        // v2.5 audit fix: rebuilding the list used to destroy the user's
        // selection (and with it the details pane) on every tick. Restore it
        // when the selected packet is still in the refreshed list.
        if (selectedReference is not null && !ReferenceEquals(SelectedPacket?.Packet, selectedReference))
        {
            SelectedPacket = desired.FirstOrDefault(r => ReferenceEquals(r.Packet, selectedReference));
        }
        ExportCsvCommand.NotifyCanExecuteChanged();
    }

    private async void OnChartTick(object? sender, EventArgs e)
    {
        if (!IsRunning || IsPaused) return;
        try
        {
            var aggregator = _capture.Aggregator;
            Throughput = aggregator.ThroughputSeries(60);

            var processes = aggregator.ProcessTraffic();
            Processes.Clear();
            foreach (var row in processes) Processes.Add(row);
            UpdateProcessSeries(processes);
            UpdateProcessFilterOptions(processes);

            var share = aggregator.ProtocolShare();
            ProtocolShare.Clear();
            foreach (var row in share) ProtocolShare.Add(row);
            ProtocolBars = [.. share.Select(r => (r.Protocol.ToString(), (double)r.Bytes))];

            var tops = aggregator.TopDestinations(10);
            DestinationBars = [.. tops.Select(r => (r.DestinationAddress, (double)r.Bytes))];

            ChartTick++;
            await RefreshEnrichmentAsync(tops);
        }
        catch (Exception ex)
        {
            // A chart-tick failure must never escape an async-void handler to
            // the dispatcher (v2.5 audit fix): log the detail; the next tick
            // retries, and enrichment faults surface separately above.
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"Chart refresh faulted: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void UpdateProcessFilterOptions(IReadOnlyList<ProcessTrafficRow> processes)
    {
        var names = processes.Select(p => p.ProcessName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var current = ProcessFilterOptions.Skip(1).ToList();
        if (current.SequenceEqual(names, StringComparer.OrdinalIgnoreCase)) return;
        var selection = SelectedProcessFilter;
        ProcessFilterOptions.Clear();
        ProcessFilterOptions.Add(_allProcessesLabel);
        foreach (var name in names) ProcessFilterOptions.Add(name);
        SelectedProcessFilter = names.Contains(selection, StringComparer.OrdinalIgnoreCase)
            ? selection
            : _allProcessesLabel;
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
        if (_enriching || _disposed) return;
        if (tops.Count == 0)
        {
            EnrichedDestinations.Clear();
            return;
        }
        _enriching = true;
        try
        {
            var enricher = _enricher;
            // v2.5 audit fix: enrich in parallel (the GeoIP lookup is local
            // and the DNS cache is concurrent) and honour the shutdown token,
            // instead of up to ~20 s of sequential reverse-DNS per tick.
            var enriched = await Task.WhenAll(tops.Select(top => enricher.EnrichAsync(top, _geoCancellation.Token)));
            if (_disposed) return;
            EnrichedDestinations.Clear();
            foreach (var item in enriched)
            {
                EnrichedDestinations.Add(new EnrichedDestinationRow(
                    item.Destination.DestinationAddress,
                    item.HostName ?? "",
                    item.GeoIp?.CountryName ?? item.GeoIp?.CountryCode ?? "",
                    item.GeoIp?.Organization ?? "",
                    item.Destination.Bytes,
                    item.Destination.Packets));
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown while enriching: nothing to report.
        }
        catch (Exception ex)
        {
            // Enrichment is display-only, but its failure is still surfaced.
            if (_disposed) return;
            GeoIpStatusText = GeoIpFailureText(GeoIpDownloadFailureKind.Unknown);
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"Enrichment faulted: {ex.GetType().Name}: {ex.Message}");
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
