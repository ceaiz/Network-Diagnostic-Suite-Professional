using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using CommunityToolkit.Mvvm.Input;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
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

    /// <summary>v2.6.0: one-line application summary (DNS query name, HTTP
    /// method + host, TLS server name) for the Application column.</summary>
    public string AppInfoText => AppProtocolDisplay.Summarize(Packet);

    partial void OnProcessNameChanged(string? value) => OnPropertyChanged(nameof(ProcessText));

    private static string FormatEndpoint(string address, int? port) =>
        port is { } p ? string.Format(CultureInfo.CurrentCulture, "{0}:{1}", address, p) : address;
}

/// <summary>Flattened top-destination row for the grid (enrichment applied).</summary>
public sealed record EnrichedDestinationRow(string Address, string HostName, string Country,
    string Organization, long Bytes, long Packets);

/// <summary>One node of the dissection TreeView (v2.6.0): wraps a core
/// <see cref="DissectionNode"/> with a display label; children are wrapped
/// eagerly because the tree is built once per selection, lazily.</summary>
public sealed class DissectionTreeNode
{
    public DissectionTreeNode(DissectionNode node)
    {
        Node = node;
        Children = [.. node.Children.Select(child => new DissectionTreeNode(child))];
    }

    public DissectionNode Node { get; }
    public IReadOnlyList<DissectionTreeNode> Children { get; }
    public string DisplayText => Node.Value is null
        ? Node.Name
        : string.Format(CultureInfo.CurrentCulture, "{0}: {1}", Node.Name, Node.Value);
    public string RangeText => Node.Length > 0
        ? string.Format(CultureInfo.CurrentCulture, "@{0}+{1}", Node.Offset, Node.Length)
        : "";
}

/// <summary>One row of the Conversations view (v2.6.0): a flattened
/// <see cref="Conversation"/> with sortable numeric columns.</summary>
public sealed class ConversationRow
{
    public ConversationRow(Conversation conversation)
    {
        Conversation = conversation;
        Key = conversation.Key;
    }

    public Conversation Conversation { get; }
    public ConversationKey Key { get; }
    public string ProtocolText => Key.Protocol;
    public string EndpointAText => FormatEndpoint(Key.EndpointA, Key.PortA);
    public string EndpointBText => FormatEndpoint(Key.EndpointB, Key.PortB);
    public long PacketsAtoB => Conversation.PacketsAtoB;
    public long PacketsBtoA => Conversation.PacketsBtoA;
    public long TotalPackets => Conversation.TotalPackets;
    public long BytesAtoB => Conversation.BytesAtoB;
    public long BytesBtoA => Conversation.BytesBtoA;
    public long TotalBytes => Conversation.TotalBytes;
    public string DurationText => Conversation.Duration.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    public string ProcessText => Conversation.TopProcess ?? "";
    public string AppProtocolText => Conversation.DominantAppProtocol?.ToString() ?? "";

    private static string FormatEndpoint(string address, int? port) =>
        port is { } p ? string.Format(CultureInfo.CurrentCulture, "{0}:{1}", address, p) : address;
}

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
    private readonly ILogger<TrafficInspectorViewModel>? _fileLog;

    /// <summary>v2.9.1 (Item 1, forensic addendum): pipeline-evidence
    /// lines — watchdog stalls, stage-counter snapshots, session
    /// rebuilds, give-ups, bundle saves — go to BOTH the in-app
    /// Diagnostics Log and the persistent file log (application.log).
    /// The owner's 2.9.0 stall left no trace on disk: the Diagnostics
    /// Log is in-memory only, application.log carried no Capture or
    /// Watchdog line at all, and the 14:54 evidence died with the app
    /// exit. A stall the owner cannot show us is a stall we cannot
    /// diagnose, so these lines must survive the process.</summary>
    private void LogPipelineEvent(string text)
    {
        _diagnostics.Add(DiagnosticsCategories.Traffic, text);
        _fileLog?.LogInformation("{Text}", text);
    }
    private readonly ISettingsService _settings;
    // v2.7.1: section health + diagnostics bundle (optional so existing
    // direct constructions in tests keep working; DI supplies both).
    private readonly SectionHealthRegistry? _health;
    private readonly DiagnosticsBundleService? _bundle;
    private bool _ingestErrorLogged;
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
    // v2.7.0 Phase 0.4: last packet whose capture-to-display latency was
    // recorded, so an unchanged buffer head is not re-counted every tick.
    private DecodedPacket? _lastLatencyPacket;
    // v2.7.0 Phase 0.4: chart-tick reentrancy guard + snapshot sequencing.
    // OnChartTick is async void (it awaits destination enrichment); without
    // the guard, ticks overlapped and a slow older tick could publish its
    // enrichment after a newer tick's fresh data — charts showing stale
    // values. A tick that finds the previous one still running is skipped:
    // the next tick reads a fresh aggregator snapshot anyway.
    private bool _chartTickInFlight;

    // v3.0.0 (§3.5, owner ruling 2026-11-29 — bounded exception to
    // the protected-code rule, this item only): warn-once latch for
    // the enrichment-timeout message. While the timeout condition
    // persists, the warning is emitted on the FIRST timed-out tick
    // only; the latch resets when an enrichment completes within
    // the guard, so a later, distinct episode warns again.
    // Enrichment timing, abandonment and results are unchanged —
    // only the repeated log emission is collected into one entry.
    private bool _enrichmentTimeoutWarned;
    private DateTime _chartTickStartedUtc = DateTime.MinValue;
    private readonly SnapshotSequenceGate _chartSequence = new();
    // v2.9.0 (Part 0, items 1+2): the capture watchdog (Core state
    // machine) — fed the produced-packet counter on every packet tick;
    // a silent pipeline is restarted, logged and recorded in the health
    // registry instead of sitting empty until the app restarts. The tick
    // guards below are the other half: a consume-path fault can no
    // longer escape a tick handler, and the chart-tick latch recovers
    // itself if an await ever wedges.
    private readonly PipelineWatchdog _watchdog;
    private bool _watchdogRestartInFlight;
    // v2.9.2 (Bug 1): NoTrafficOnAdapter tracking — the classifier's
    // per-tick signal snapshots and the surfacing latch, so a silent
    // adapter produces ONE banner/log episode, not one per tick, and
    // never consumes watchdog restarts.
    private long _lastLoopIterations;
    private long _lastEnqueuedValue;
    private DateTime? _noTrafficSinceUtc;
    private bool _noTrafficSurfaced;
    // v2.9.2 (Phase 2, item 5): live-rate line state — packets/s from
    // the enqueued counter's delta between packet ticks.
    private long _lastRateEnqueued;
    private DateTime _lastRateUtc = DateTime.MinValue;

    [ObservableProperty]
    private string _throughputText = "";
    // v2.9.1 (Item 1): periodic stage-counter logging + UI consume side.
    private DateTime _lastStageLogUtc = DateTime.MinValue;
    private long _uiRefreshCount;
    private int _lastRefreshRows;
    private bool _packetTickFaultLogged;

    /// <summary>v2.9.0 (Part 0, item 2): false while the Inspector page
    /// is not the visible section. The view sets it on load/unload; while
    /// hidden, the timers keep only the liveness/watchdog checks and skip
    /// the expensive list/chart rebuilds entirely — hidden sections must
    /// not burn the UI thread. Nothing is lost: the buffer and aggregator
    /// keep filling, and the first tick after returning re-renders the
    /// current state.</summary>
    public bool IsViewActive { get; set; } = true;
    // v2.6.0: packets loaded from a pcapng file for offline analysis (oldest
    // first, as read). Null while the Inspector shows the live buffer only.
    private IReadOnlyList<DecodedPacket>? _offlinePackets;
    // v2.6.0: active conversation click-through filter (null = all packets).
    private ConversationKey? _conversationFilter;
    private string? _lastLoggedCaptureDetail;
    private string _allProcessesLabel = "";

    public TrafficInspectorViewModel(LiveCaptureService capture, IUiNotifier notifier,
        AppDiagnosticsLog diagnostics, ISettingsService settings,
        SectionHealthRegistry? health = null, DiagnosticsBundleService? bundle = null,
        ILogger<TrafficInspectorViewModel>? fileLog = null)
    {
        _capture = capture;
        _notifier = notifier;
        _diagnostics = diagnostics;
        _settings = settings;
        _health = health;
        _bundle = bundle;
        _fileLog = fileLog;
        _geoDatabase = new LocalGeoIpDatabase(GeoIpDirectory);
        _enricher = new DestinationEnricher(_geoDatabase);
        _geoIpStatusText = _geoDatabase.IsAvailable
            ? L("Str.Vm.Traffic.GeoIpReady", "GeoIP: DB-IP databases ready — destinations are enriched locally.")
            : L("Str.Vm.Traffic.GeoIpPending", "GeoIP: databases not downloaded yet — destinations show without country/organization.");
        // v2.7.0 Phase 0.4: Normal priority, not Background. Background sits
        // below Render/Loaded in the dispatcher queue, so under rendering
        // load (other pages animating, window resizing) the refresh ticks
        // were starved for seconds — the reported "traffic appears several
        // seconds late / charts look stale" delay. The handlers only read
        // in-memory snapshots and mutate collections (measured at well
        // under 1 ms of data work per tick), so running them at Normal —
        // with ordinary UI work, ahead of render passes — cannot jank the
        // UI, and rendering of the changes still happens at Render priority
        // right after. Intervals are unchanged (500 ms packets / 1 s charts):
        // the cadence was never the problem, the starvation was.
        _packetTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };
        _packetTimer.Tick += OnPacketTick;
        _chartTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _chartTimer.Tick += OnChartTick;
        // v2.9.0 (Part 0, item 1): capture watchdog, window from settings.
        _watchdog = new PipelineWatchdog("Live Traffic",
            TimeSpan.FromSeconds(Math.Clamp(_settings.Current.PipelineStallWindowSeconds, 1, 600)));
        _watchdog.StallDetected += (_, info) =>
        {
            var text = string.Format(CultureInfo.CurrentCulture,
                "Watchdog: {0} produced nothing for {1:0} s while running (last progress: {2} item(s)) — restarting the pipeline.",
                info.Pipeline, info.StalledFor.TotalSeconds, info.LastProgressValue)
                // v2.9.1 (Item 1): every stall line carries the stage
                // counters, so the log shows WHICH stage stopped.
                + " " + _capture.GetStageSnapshot().Format();
            LogPipelineEvent(text);
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — {1}", DateTime.Now, text));
        };
        // v2.7.0 (Phase 2): low-resource mode — the two UI refresh timers
        // run at 3× their normal interval (packets 500 ms → 1500 ms,
        // charts 1 s → 3 s) via LowResourcePolicy. Priority stays Normal
        // (Phase 0.4). Capture itself, the ring buffer and its drop policy
        // are NOT touched: every packet is still captured and buffered;
        // only how often this view model reads snapshots slows. Applied at
        // construction and live on every settings save.
        ApplyRefreshIntervals();
        _settings.SettingsChanged += OnSettingsChangedForRefreshRate;

        RefreshAdapterOptions();
        _allProcessesLabel = L("Str.Traffic.AllProcesses", "All processes");
        ProcessFilterOptions.Add(_allProcessesLabel);
        _selectedProcessFilter = _allProcessesLabel;
        ProtocolFilterOptions.Add(L("Str.Traffic.AllProtocols", "All protocols"));
        foreach (var protocol in Enum.GetValues<TrafficProtocol>()) ProtocolFilterOptions.Add(protocol.ToString());
    }

    private static string L(string key, string fallback) => LocalizationService.Get(key, fallback);

    /// <summary>Normal (non-low-resource) refresh intervals for the two UI
    /// timers; the low-resource values are derived, never stored.</summary>
    private static readonly TimeSpan PacketIntervalNormal = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ChartIntervalNormal = TimeSpan.FromSeconds(1);

    private void OnSettingsChangedForRefreshRate(object? sender, AppSettings settings) =>
        ApplyRefreshIntervals();

    /// <summary>Re-derives both timer intervals from the current
    /// LowResourceMode setting (×3 when on). Safe to call while the timers
    /// run — DispatcherTimer picks the new interval up on the next tick.</summary>
    private void ApplyRefreshIntervals()
    {
        var lowResource = _settings.Current.LowResourceMode;
        _packetTimer.Interval = LowResourcePolicy.ScaleRefreshInterval(PacketIntervalNormal, lowResource);
        _chartTimer.Interval = LowResourcePolicy.ScaleRefreshInterval(ChartIntervalNormal, lowResource);
        // v2.9.0: the watchdog's stall window follows the setting live.
        if (_watchdog is not null)
            _watchdog.StallWindow = TimeSpan.FromSeconds(
                Math.Clamp(_settings.Current.PipelineStallWindowSeconds, 1, 600));
    }

    /// <summary>GeoIP database folder (DB-IP lite .mmdb files), under the
    /// per-user local app-data folder for this app.</summary>
    public static string GeoIpDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetworkDiagnosticSuiteProfessional", "geoip");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _interfaceText = "";

    /// <summary>v2.9.2 (Bug 1g): one entry of the adapter dropdown —
    /// the Auto sentinel (Candidate null) or one ranked adapter.</summary>
    public sealed class AdapterChoice
    {
        public AdapterChoice(string label, CaptureAdapterCandidate? candidate)
        {
            Label = label;
            Candidate = candidate;
        }

        public string Label { get; }
        public CaptureAdapterCandidate? Candidate { get; }
        public override string ToString() => Label;
    }

    /// <summary>v2.9.2 (Bug 1g): adapter dropdown entries — Auto first,
    /// then the ranked candidates (default-route owner first).</summary>
    public System.Collections.ObjectModel.ObservableCollection<AdapterChoice> AdapterOptions { get; } = [];

    [ObservableProperty]
    private AdapterChoice? _selectedAdapterChoice;

    /// <summary>Rebuilds the adapter dropdown from the current OS
    /// adapter list, preserving the current pick by address. Called at
    /// construction and before every start, so a VPN that connected
    /// after launch still appears.</summary>
    public void RefreshAdapterOptions()
    {
        var currentIp = SelectedAdapterChoice?.Candidate?.IPv4;
        AdapterOptions.Clear();
        AdapterOptions.Add(new AdapterChoice(
            L("Str.Traffic.AdapterAuto", "Auto (recommended)"), null));
        foreach (var candidate in LiveCaptureService.GetRankedAdapters())
            AdapterOptions.Add(new AdapterChoice(candidate.DisplayText, candidate));
        SelectedAdapterChoice =
            AdapterOptions.FirstOrDefault(a => a.Candidate?.IPv4 == currentIp)
            ?? AdapterOptions[0];
    }

    /// <summary>The localized NoTrafficOnAdapter guidance (Bug 1f),
    /// naming the adapter that is delivering nothing.</summary>
    private string NoTrafficText()
    {
        var adapter = _capture.ActiveAdapter?.DisplayText
            ?? _capture.ActiveInterface
            ?? ResolveInterface();
        return string.Format(CultureInfo.CurrentCulture,
            L("Str.Vm.Traffic.NoTrafficOnAdapter",
                "No packets are arriving on {0}. If you use a VPN, your traffic may flow through the VPN adapter instead — pick it in the Adapter list or choose Auto. Running the app as administrator, or reinstalling Npcap in WinPcap-compatible mode, can also help."),
            adapter);
    }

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

    /// <summary>
    /// v2.7.1 (item 9): the in-section error banner text. Set when capture
    /// start fails or the backend dies mid-run; null while healthy. A blank
    /// silent section is a bug, not a state — failures surface here, in
    /// the Diagnostics Log, and in the SectionHealthRegistry.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSectionError))]
    private string? _sectionError;

    /// <summary>True while <see cref="SectionError"/> carries a failure to show.</summary>
    public bool HasSectionError => SectionError is not null;

    /// <summary>v2.7.1: copies the diagnostics bundle from the error banner.</summary>
    [RelayCommand]
    private void CopyDiagnostics() => _bundle?.CopyBundleToClipboard();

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

    /// <summary>v2.6.0: true while a pcapng file is loaded for offline analysis.</summary>
    [ObservableProperty] private bool _isOfflineMode;

    /// <summary>v2.6.0: application-protocol chip filter (null = all).</summary>
    [ObservableProperty] private AppProtocolKind? _appProtocolFilter;

    /// <summary>v2.6.0: label naming the active quick-filter chip, "" when none.</summary>
    [ObservableProperty] private string _activeChipText = "";

    /// <summary>v2.6.0: free-text filter over the Conversations view.</summary>
    [ObservableProperty] private string _conversationSearchText = "";

    /// <summary>v2.6.0: the conversation selected in the Conversations view;
    /// selecting one filters the packet list to its packets.</summary>
    [ObservableProperty] private ConversationRow? _selectedConversation;

    /// <summary>v2.6.0: summary of the active conversation filter, "" when none.</summary>
    [ObservableProperty] private string _conversationFilterSummary = "";

    /// <summary>v2.6.0: title of the Follow Stream view (the conversation key).</summary>
    [ObservableProperty] private string _streamTitle = "";

    /// <summary>v2.6.0: reconstructed A→B payload text.</summary>
    [ObservableProperty] private string _streamForwardText = "";

    /// <summary>v2.6.0: reconstructed B→A payload text.</summary>
    [ObservableProperty] private string _streamReverseText = "";

    /// <summary>v2.6.0: stream status line (byte counts, or the no-payload note).</summary>
    [ObservableProperty] private string _streamStatusText = L("Str.Vm.Traffic.StreamNoSelection",
        "Select a packet or a conversation to follow its stream.");

    /// <summary>v2.6.0: false when the selected packet retains no raw bytes,
    /// so no dissection tree can be built for it.</summary>
    [ObservableProperty] private bool _hasDissection;

    /// <summary>Incremented on every 1 s chart sample; the page re-renders its charts when it changes.</summary>
    [ObservableProperty] private long _chartTick;

    public ObservableCollection<PacketRow> Packets { get; } = [];
    public ObservableCollection<PacketField> DetailFields { get; } = [];

    /// <summary>v2.6.0: dissection tree roots for the selected packet.</summary>
    public ObservableCollection<DissectionTreeNode> DissectionTree { get; } = [];

    /// <summary>v2.6.0: rows of the Conversations view.</summary>
    public ObservableCollection<ConversationRow> Conversations { get; } = [];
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

    /// <summary>GeoIP country aggregation (v2.8.0 item 18): bytes per
    /// destination country from the enriched top destinations — the same
    /// DB-IP lite country data the destination rows show, rolled up for
    /// the country bar-map chart. Rebuilt on every enrichment refresh.</summary>
    public IReadOnlyList<(string Label, double Value)> CountryBars { get; private set; } = [];

    // v2.8.0 (item 16): per-second throughput buckets accumulated across
    // chart ticks (the aggregator itself only retains the last hour), so
    // the hour-of-day heatmap covers the whole capture session. Keyed by
    // bucket timestamp; merging the aggregator's last-hour series each
    // tick is idempotent.
    private readonly Dictionary<DateTimeOffset, ThroughputBucket> _throughputHistory = [];

    /// <summary>Accumulated per-second throughput for this capture session,
    /// oldest first — the heatmap's data source.</summary>
    public IReadOnlyList<ThroughputBucket> ThroughputHistory =>
        [.. _throughputHistory.Values.OrderBy(b => b.Timestamp)];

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
    private bool CanCopyDetails() => SelectedPacket is not null;
    private bool CanSavePcapNg() => _capture.Buffer.Count > 0 || (_offlinePackets?.Count ?? 0) > 0;

    /// <summary>True when the packet list has a source to refresh from (live or offline).</summary>
    private bool HasPacketSource => IsRunning || IsOfflineMode;

    partial void OnSelectedProtocolFilterIndexChanged(int value) { if (HasPacketSource && !IsPaused) RefreshPackets(); }
    partial void OnSelectedProcessFilterChanged(string value) { if (HasPacketSource && !IsPaused) RefreshPackets(); }
    partial void OnAddressFilterTextChanged(string value) { if (HasPacketSource && !IsPaused) RefreshPackets(); }
    partial void OnAppProtocolFilterChanged(AppProtocolKind? value) { if (HasPacketSource && !IsPaused) RefreshPackets(); }
    partial void OnConversationSearchTextChanged(string value) { if (!IsPaused) RefreshConversations(); }

    partial void OnSelectedConversationChanged(ConversationRow? value)
    {
        _conversationFilter = value?.Key;
        ConversationFilterSummary = value is null
            ? ""
            : string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.ConversationFilterSummary", "Showing packets of {0}"), value.Key.ToString());
        if (value is not null) RebuildStream(value.Key);
        if (HasPacketSource && !IsPaused) RefreshPackets();
    }

    partial void OnSelectedPacketChanged(PacketRow? value)
    {
        DetailFields.Clear();
        DissectionTree.Clear();
        HasDissection = false;
        CopyPacketDetailsCommand.NotifyCanExecuteChanged();
        if (value is null)
        {
            SelectedPacketSummary = "";
            return;
        }
        foreach (var field in value.Packet.Details) DetailFields.Add(field);

        // v2.6.0: the application summary is a detail field too, and the
        // dissection tree is built lazily here — only for the one selected
        // packet, and only when it retained raw frame bytes. Packets without
        // raw bytes keep the flat details only, with no error.
        var appSummary = AppProtocolDisplay.Summarize(value.Packet);
        if (appSummary.Length > 0)
        {
            DetailFields.Add(new PacketField("App.Info", appSummary));
        }
        if (value.Packet.RawFrame.Length > 0 &&
            PacketDissector.Dissect(value.Packet) is { } root)
        {
            DissectionTree.Add(new DissectionTreeNode(root));
            HasDissection = true;
        }

        // Follow Stream follows the selected packet unless a conversation
        // selection already owns the stream view.
        if (SelectedConversation is null)
        {
            RebuildStream(ConversationKey.FromPacket(value.Packet, out _));
        }

        // v2.5.0 Phase 2: the pane also carries the attributed process and
        // the GeoIP country/organization of the remote side.
        var attributed = _capture.Attribution.TryGetProcess(value.Packet, out var pid, out var name);
        if (attributed)
        {
            DetailFields.Add(new PacketField("Process.Name", name ?? string.Format(
                CultureInfo.CurrentCulture, "PID {0}", pid)));
            DetailFields.Add(new PacketField("Process.Id", pid.ToString(CultureInfo.InvariantCulture)));
        }
        else if (!string.IsNullOrWhiteSpace(value.ProcessName))
        {
            DetailFields.Add(new PacketField("Process.Name", value.ProcessName));
        }

        // v2.9.0 (Part B, item 8): the attribution SOURCE, shown honestly.
        // A DNS packet whose query was observed on the
        // Microsoft-Windows-DNS-Client ETW provider says so (with the
        // emitting PID when nothing else named a process); anything the
        // connection table named says so; the rest is plainly Unknown.
        var etwMatch = value.Packet.AppInfo?.Dns?.QueryName is { } queryName
            ? _capture.DnsEtw.Observations.Match(queryName, value.Packet.Timestamp, TimeSpan.FromSeconds(5))
            : null;
        if (etwMatch is not null)
        {
            DetailFields.Add(new PacketField("Process.AttributionSource",
                "ETW · Microsoft-Windows-DNS-Client"));
            if (!attributed && string.IsNullOrWhiteSpace(value.ProcessName))
            {
                DetailFields.Add(new PacketField("Process.Name", string.Format(
                    CultureInfo.CurrentCulture, "PID {0}", etwMatch.ProcessId)));
                DetailFields.Add(new PacketField("Process.Id",
                    etwMatch.ProcessId.ToString(CultureInfo.InvariantCulture)));
            }
        }
        else
        {
            DetailFields.Add(new PacketField("Process.AttributionSource",
                attributed || !string.IsNullOrWhiteSpace(value.ProcessName)
                    ? "Connection table"
                    : "Unknown"));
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
            // v2.9.2 (Bug 1g/1b): an explicit adapter pick starts on that
            // adapter; "Auto" runs the ranked probing start; the
            // free-text Interface box stays as the advanced override and
            // wins over both, exactly as before.
            RefreshAdapterOptions();
            var advanced = (InterfaceText ?? "").Trim();
            if (advanced.Length > 0)
            {
                await _capture.StartAsync(advanced);
            }
            else if (SelectedAdapterChoice?.Candidate is { } chosen)
            {
                await _capture.StartAsync(chosen.IPv4);
            }
            else
            {
                await _capture.StartAutoAsync();
            }
            foreach (var attempt in _capture.ProbeAttempts)
                LogPipelineEvent("Capture " + attempt);
            _lastLoopIterations = _capture.StageCounters.LoopIterations;
            _lastEnqueuedValue = _capture.StageCounters.Enqueued;
            _noTrafficSinceUtc = null;
            _noTrafficSurfaced = false;
            IsRunning = _capture.IsRunning;
            if (IsRunning)
            {
                // v2.7.1: a healthy start clears any previous banner/health error.
                SectionError = null;
                _ingestErrorLogged = false;
                _packetTickFaultLogged = false;
                _health?.RecordTrafficError(null);
                // v2.6.0: starting live capture supersedes any offline file:
                // the loaded packets leave the shared buffer/aggregator so
                // live and offline traffic never mix in one display.
                if (IsOfflineMode)
                {
                    _offlinePackets = null;
                    IsOfflineMode = false;
                    _capture.Buffer.Clear();
                    _capture.Aggregator.Clear();
                    SelectedConversation = null;
                    Conversations.Clear();
                }
                _packetTimer.Start();
                _chartTimer.Start();
                _watchdog.SetRunning(true);
                UpdateStatusFromCapture();
                // v2.9.2 (Bug 1c): an auto-probed start that found no
                // delivering adapter surfaces the NoTrafficOnAdapter
                // guidance immediately, not after a watchdog window.
                if (_capture.StartedWithoutTraffic)
                {
                    _noTrafficSurfaced = true;
                    SectionError = NoTrafficText();
                    _health?.RecordTrafficError(SectionError);
                }
                _notifier.SetStatus(StatusText);
                // GeoIP databases download in the background (first use only);
                // capture does not wait for them.
                _ = EnsureGeoIpAsync();
            }
            else
            {
                StatusText = CaptureFailureText(_capture.FailureKind);
                LogCaptureDetail();
                // v2.7.1: the failure is also a banner + health record, not
                // only a status line — a failed start must be unmissable.
                SectionError = StatusText;
                _health?.RecordTrafficError(_capture.LastError ?? StatusText);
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
            SectionError = StatusText;
            _health?.RecordTrafficError($"{ex.GetType().Name}: {ex.Message}");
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
            _watchdog.SetRunning(false);
            IsRunning = false;
            ThroughputText = "";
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

    /// <summary>v2.6.0: toggles the coherent pause (Ctrl+Space in the page).
    /// Unpausing refreshes every view from the current buffer at once.</summary>
    [RelayCommand]
    private void TogglePause()
    {
        IsPaused = !IsPaused;
        if (!IsPaused && HasPacketSource)
        {
            RefreshPackets();
            RefreshConversations();
        }
    }

    /// <summary>v2.6.0: clears the packet buffer and all derived views
    /// (Ctrl+L in the page). Capture itself keeps running when live.</summary>
    [RelayCommand]
    private void ClearBuffer()
    {
        _capture.Buffer.Clear();
        _capture.Aggregator.Clear();
        if (IsOfflineMode) _offlinePackets = [];
        _rowCache.Clear();
        SelectedConversation = null;
        SelectedPacket = null;
        Packets.Clear();
        Conversations.Clear();
        PacketCount = 0;
        DroppedCount = 0;
        StreamTitle = "";
        StreamForwardText = "";
        StreamReverseText = "";
        StreamStatusText = L("Str.Vm.Traffic.StreamNoSelection",
            "Select a packet or a conversation to follow its stream.");
        StatusText = L("Str.Vm.Traffic.BufferCleared", "Packet buffer cleared.");
        _notifier.SetStatus(StatusText);
        ExportCsvCommand.NotifyCanExecuteChanged();
        SavePcapNgCommand.NotifyCanExecuteChanged();
    }

    /// <summary>v2.6.0: one-click copy of the selected packet's details.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyDetails))]
    private void CopyPacketDetails()
    {
        if (SelectedPacket is not { } row) return;
        try
        {
            DialogService.SetClipboardText(PacketDetailsText.Build(row.Packet, row.ProcessName));
            StatusText = L("Str.Vm.Traffic.Copied", "Packet details copied to the clipboard.");
            _notifier.ShowToast(StatusText, "Good");
        }
        catch (Exception ex)
        {
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"Copy details faulted: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>v2.6.0 quick-filter chips: "Dns"/"Http"/"Tls" toggle the
    /// application-protocol filter; selecting the active chip again clears it.</summary>
    [RelayCommand]
    private void ApplyAppFilter(string? kindName)
    {
        if (!Enum.TryParse<AppProtocolKind>(kindName, ignoreCase: false, out var kind)) return;
        AppProtocolFilter = AppProtocolFilter == kind ? null : kind;
        ActiveChipText = AppProtocolFilter is { } active
            ? string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.AppFilterActive", "Application filter: {0}"), active.ToString())
            : "";
    }

    /// <summary>v2.6.0 quick-filter chip: filter by the process of the
    /// currently selected packet.</summary>
    [RelayCommand]
    private void ApplySelectedProcessChip()
    {
        if (SelectedPacket is not { } row) return;
        var name = row.ProcessName ?? row.Packet.ProcessName;
        if (string.IsNullOrWhiteSpace(name)) return;
        // The process combo only lists aggregator-known names; add the
        // selected packet's process so the chip works for any packet.
        if (!ProcessFilterOptions.Contains(name)) ProcessFilterOptions.Add(name);
        SelectedProcessFilter = name;
        ActiveChipText = string.Format(CultureInfo.CurrentCulture,
            L("Str.Vm.Traffic.AppFilterActive", "Application filter: {0}"), name);
    }

    /// <summary>v2.6.0: clears the conversation click-through filter.</summary>
    [RelayCommand]
    private void ClearConversationFilter()
    {
        // OnSelectedConversationChanged does the filter/summary refresh.
        SelectedConversation = null;
    }

    /// <summary>v2.6.0: rebuilds the Conversations view on demand.</summary>
    [RelayCommand]
    private void RefreshConversationsNow() => RefreshConversations();

    /// <summary>v2.6.0: saves the current buffer (live or offline) as pcapng,
    /// via the same save-file dialog pattern as the CSV/session exports.</summary>
    [RelayCommand(CanExecute = nameof(CanSavePcapNg))]
    private async Task SavePcapNgAsync()
    {
        var path = DialogService.PickSaveFile(
            L("Str.Vm.Traffic.PcapNgFilter", "Packet capture (pcapng)|*.pcapng"),
            "traffic.pcapng",
            L("Str.Vm.Traffic.PcapNgSaveTitle", "Save packet capture"));
        if (path is null) return;
        try
        {
            var packets = CurrentPacketsOldestFirst();
            int written;
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                written = PcapNgWriter.Write(stream, packets);
            }
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.PcapNgSaved", "Saved {0} packet(s) to {1}."),
                written, Path.GetFileName(path));
            _notifier.ShowToast(StatusText, "Good");
        }
        catch (Exception ex)
        {
            StatusText = L("Str.Vm.Traffic.PcapNgSaveFailed", "The pcapng file could not be saved.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"pcapng save faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
        }
    }

    /// <summary>v2.9.0 (Part B, item 10): saves ONLY the packets in the
    /// current filtered view (the rows the list shows right now, with
    /// every active filter applied) as pcapng — the whole-buffer save
    /// above stays available for the unfiltered capture.</summary>
    [RelayCommand(CanExecute = nameof(CanExportCsv))]
    private async Task SaveFilteredPcapNgAsync()
    {
        var path = DialogService.PickSaveFile(
            L("Str.Vm.Traffic.PcapNgFilter", "Packet capture (pcapng)|*.pcapng"),
            "traffic-filtered.pcapng",
            L("Str.Vm.Traffic.PcapNgSaveTitle", "Save packet capture"));
        if (path is null) return;
        try
        {
            // Packets is newest-first (display order); the writer wants
            // capture order.
            var packets = Packets.Select(r => r.Packet).Reverse().ToList();
            int written;
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                written = PcapNgWriter.Write(stream, packets);
            }
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.PcapNgSavedFiltered", "Saved {0} filtered packet(s) to {1}."),
                written, Path.GetFileName(path));
            _notifier.ShowToast(StatusText, "Good");
        }
        catch (Exception ex)
        {
            StatusText = L("Str.Vm.Traffic.PcapNgSaveFailed", "The pcapng file could not be saved.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"filtered pcapng save faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
        }
    }

    /// <summary>v2.9.0 (Part B, item 10): exports the conversation list
    /// as CSV into a fresh Exports/Network run folder.</summary>
    [RelayCommand]
    private async Task ExportConversationsCsvAsync()
    {
        try
        {
            var conversations = Conversations.Select(r => r.Conversation).ToList();
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var section = OutputPaths.EnsureSection(run, ExportSection.Network);
            var path = Path.Combine(section, "traffic-conversations.csv");
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream))
            {
                ConversationCsvExporter.WriteTo(writer, conversations);
            }
            OutputPaths.WriteRunManifest(run, "Traffic Inspector conversations export (Network section)", AppVersion.Value);
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.ConversationsExported", "Exported {0} conversation(s) to Exports/{1}."),
                conversations.Count, OutputPaths.RelativeToExportsRoot(run, configuredRoot: _settings.Current.ReportDirectory));
            _notifier.ShowToast(StatusText, "Good");
        }
        catch (Exception ex)
        {
            StatusText = L("Str.Vm.Traffic.ConversationsExportFailed", "The conversations export failed.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"conversations CSV faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
        }
    }

    /// <summary>v2.9.0 (Part B, item 10): saves ONLY the selected
    /// conversation's packets (one flow) as pcapng.</summary>
    [RelayCommand]
    private async Task SaveConversationPcapNgAsync()
    {
        if (SelectedConversation is not { } row) return;
        var path = DialogService.PickSaveFile(
            L("Str.Vm.Traffic.PcapNgFilter", "Packet capture (pcapng)|*.pcapng"),
            "conversation.pcapng",
            L("Str.Vm.Traffic.PcapNgSaveTitle", "Save packet capture"));
        if (path is null) return;
        try
        {
            var key = row.Key;
            var packets = CurrentPacketsOldestFirst()
                .Where(p => ConversationKey.FromPacket(p, out _) == key)
                .ToList();
            int written;
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                written = PcapNgWriter.Write(stream, packets);
            }
            StatusText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.PcapNgSaved", "Saved {0} packet(s) to {1}."),
                written, Path.GetFileName(path));
            _notifier.ShowToast(StatusText, "Good");
        }
        catch (Exception ex)
        {
            StatusText = L("Str.Vm.Traffic.PcapNgSaveFailed", "The pcapng file could not be saved.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"conversation pcapng save faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
        }
    }

    /// <summary>
    /// v2.6.0: opens a pcapng file for offline analysis. Live capture is
    /// stopped first; the decoded packets feed the same ring buffer and
    /// aggregator the live path uses, so list, charts, conversations and
    /// stream all work unchanged. A corrupt file produces ONE plain
    /// localized message; the technical detail goes to the Diagnostics Log
    /// only (the v2.5.0 capture/GeoIP error-cleanup pattern).
    /// </summary>
    [RelayCommand]
    private async Task OpenPcapNgAsync()
    {
        var path = DialogService.PickOpenFile(
            L("Str.Vm.Traffic.PcapNgFilter", "Packet capture (pcapng)|*.pcapng"),
            L("Str.Vm.Traffic.PcapNgOpenTitle", "Open packet capture"));
        if (path is null) return;
        if (IsRunning) await StopAsync();
        IReadOnlyList<DecodedPacket> packets;
        try
        {
            // v2.9.0 (Part C, finding 17): the parse is CPU- and
            // memory-heavy — run it on a background thread so a large
            // capture cannot freeze the Inspector UI while it loads.
            packets = await Task.Run(() =>
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return PcapNgReader.ReadPackets(stream, IsLocalAddressForOffline);
            });
        }
        catch (PcapNgFormatException ex)
        {
            StatusText = L("Str.Vm.Traffic.PcapNgCorrupt",
                "That file could not be opened: it is not a valid pcapng capture, or it is damaged.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"pcapng open rejected '{Path.GetFileName(path)}': {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
            return;
        }
        catch (Exception ex)
        {
            StatusText = L("Str.Vm.Traffic.PcapNgOpenFailed", "That capture file could not be opened.");
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"pcapng open faulted: {ex.GetType().Name}: {ex.Message}");
            _notifier.ShowToast(StatusText, "Warning");
            return;
        }

        _offlinePackets = packets;
        IsOfflineMode = true;
        _capture.Buffer.Clear();
        _capture.Aggregator.Clear();
        foreach (var packet in packets)
        {
            _capture.Buffer.Add(packet);
            _capture.Aggregator.Observe(packet, packet.ProcessName);
        }
        SelectedConversation = null;
        PacketCount = packets.Count;
        DroppedCount = _capture.Buffer.DroppedCount;
        RefreshPackets();
        RefreshConversations();
        StatusText = string.Format(CultureInfo.CurrentCulture,
            L("Str.Vm.Traffic.PcapNgLoaded",
                "Loaded {0} packet(s) from {1} for offline analysis. Live capture is stopped."),
            packets.Count, Path.GetFileName(path));
        _notifier.SetStatus(StatusText);
        SavePcapNgCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Local-address test for offline decoding: same rule as the
    /// live capture service (loopback plus every unicast address).</summary>
    private static bool IsLocalAddressForOffline(System.Net.IPAddress ip)
    {
        if (ip.Equals(System.Net.IPAddress.Loopback) || ip.Equals(System.Net.IPAddress.IPv6Loopback)) return true;
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.Equals(ip)) return true;
                }
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            // Loopback-only direction detection is an acceptable degradation.
        }
        return false;
    }

    /// <summary>All packets currently shown, oldest first: the offline file
    /// when one is loaded, otherwise the live ring buffer.</summary>
    private IReadOnlyList<DecodedPacket> CurrentPacketsOldestFirst()
    {
        if (_offlinePackets is not null) return _offlinePackets;
        var snapshot = _capture.Buffer.Snapshot(int.MaxValue);
        var oldestFirst = new List<DecodedPacket>(snapshot.Count);
        for (var i = snapshot.Count - 1; i >= 0; i--) oldestFirst.Add(snapshot[i]);
        return oldestFirst;
    }

    /// <summary>
    /// Rebuilds the Conversations view from the current buffer. Called from
    /// the 1 s chart tick and on demand; the chart tick already returns early
    /// while paused, so a paused display never mutates under the user.
    /// </summary>
    private void RefreshConversations()
    {
        var selectedKey = SelectedConversation?.Key;
        var all = ConversationAggregator.Aggregate(CurrentPacketsOldestFirst());
        var search = (ConversationSearchText ?? "").Trim();
        Conversations.Clear();
        ConversationRow? selection = null;
        foreach (var conversation in all)
        {
            if (search.Length > 0 && !ConversationMatchesSearch(conversation, search)) continue;
            var row = new ConversationRow(conversation);
            Conversations.Add(row);
            if (selectedKey is not null && conversation.Key.Equals(selectedKey)) selection = row;
        }
        // Restore the selection by key without re-triggering the filter
        // handler's stream rebuild more than once.
        if (!ReferenceEquals(SelectedConversation, selection) &&
            (selection is not null || SelectedConversation is not null))
        {
            SelectedConversation = selection;
        }
    }

    private static bool ConversationMatchesSearch(Conversation conversation, string search) =>
        conversation.Key.EndpointA.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        conversation.Key.EndpointB.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        conversation.Key.Protocol.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        (conversation.TopProcess?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (conversation.DominantAppProtocol?.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>Rebuilds the Follow Stream view for one conversation from
    /// the current buffer (TCP reassembly and UDP concatenation alike).</summary>
    private void RebuildStream(ConversationKey key)
    {
        var reconstruction = StreamReconstructor.Reconstruct(key, CurrentPacketsOldestFirst());
        StreamTitle = key.ToString();
        StreamForwardText = reconstruction.ForwardText;
        StreamReverseText = reconstruction.ReverseText;
        StreamStatusText = reconstruction.ForwardPayload.Length == 0 && reconstruction.ReversePayload.Length == 0
            ? L("Str.Vm.Traffic.StreamNoPayload", "This conversation has no payload bytes to show.")
            : string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.StreamSummary", "{0} · {1} bytes A→B, {2} bytes B→A"),
                key.Protocol, reconstruction.ForwardPayload.Length, reconstruction.ReversePayload.Length);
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
        CaptureFailureKind.NoTrafficOnAdapter => L("Str.Vm.Traffic.ErrNoTraffic",
            "Capture is running, but no packets are arriving on the selected adapter. If you use a VPN, pick the VPN adapter (or Auto) in the Adapter list."),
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
        if (text.Length > 0) return text;
        // A watchdog rebuild restarts on the adapter capture is actually
        // bound to, not a fresh guess.
        if (_capture.ActiveInterface is { } active) return active;
        if (SelectedAdapterChoice?.Candidate is { } chosen) return chosen.IPv4;
        return LiveCaptureService.ResolveDefaultInterface();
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
        // v2.9.0 (Part 0, item 1): the consume tick is guarded. Before
        // this, any exception inside the refresh (attribution lookup,
        // filter, collection rebuild) escaped the timer handler to the
        // dispatcher's "Unexpected error" path — and if the same state
        // kept throwing, EVERY tick faulted the same way and the list
        // simply never updated again while capture ran on. Now a fault
        // is logged once, shown on the banner, and the next tick retries.
        try
        {
            OnPacketTickCore();
        }
        catch (Exception ex)
        {
            if (!_packetTickFaultLogged)
            {
                _packetTickFaultLogged = true;
                _diagnostics.Add(DiagnosticsCategories.Traffic,
                    $"Packet refresh faulted (the tick keeps retrying): {ex.GetType().Name}: {ex.Message}");
                SectionError = string.Format(CultureInfo.CurrentCulture,
                    L("Str.Vm.Traffic.RefreshFault", "The packet view hit a problem refreshing ({0}); it keeps retrying — see the Diagnostics Log."), ex.Message);
                _health?.RecordTrafficError($"{ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void OnPacketTickCore()
    {
        if (!IsRunning) return;
        if (!_capture.IsRunning)
        {
            // While the watchdog is mid-restart the backend is briefly
            // down BY DESIGN: that is not a death, so do not tear the
            // section down for it.
            if (_watchdogRestartInFlight) return;
            // The capture backend died on its own: reflect it, with its error.
            _packetTimer.Stop();
            _chartTimer.Stop();
            _watchdog.SetRunning(false);
            IsRunning = false;
            UpdateStatusFromCapture();
            // v2.7.1: a mid-run death is a banner + health record too, so
            // the section can never sit blank and silent behind a dead loop.
            SectionError = StatusText;
            _health?.RecordTrafficError(_capture.LastError ?? StatusText);
            return;
        }
        // v2.7.1: per-packet ingest failures are contained by the capture
        // service's IngestGuard; surface the first one in the Diagnostics
        // Log (once per run) instead of letting packets vanish quietly.
        if (!_ingestErrorLogged && _capture.IngestGuard.TotalErrors > 0)
        {
            _ingestErrorLogged = true;
            _diagnostics.Add(DiagnosticsCategories.Traffic,
                $"Packet ingest errors: {_capture.IngestGuard.TotalErrors} so far (first: {_capture.IngestGuard.FirstError})");
        }
        // v2.9.0 (Part 0, item 1): feed the watchdog the produced-packet
        // counter. This runs even while paused or hidden: production
        // health is independent of what the display is doing.
        // v2.9.1 (Item 1): the counter is the LIFETIME enqueued stage
        // counter, not the per-session buffer total. The buffer total
        // froze at the dead session's ~443 across every 2.9.0 restart
        // (the owner's log), and a rebuilt session's fresh buffer would
        // RESET the signal — a still-dead pipeline could then look like
        // progress. The lifetime counter only moves when a packet truly
        // reaches the buffer, in any session.
        _watchdog.ReportProgress(_capture.StageCounters.Enqueued);
        // v2.9.2 (Bug 1c): classify BEFORE letting the watchdog decide.
        // A live loop on an adapter that has never delivered a frame is
        // NoTrafficOnAdapter — the watchdog must not burn restarts
        // rebuilding that session (the owner's 2.9.1 bundle: loop
        // advancing, captured = 0, three rebuilds, give-up). Only a
        // genuinely silent pipeline (loop frozen, or frames that
        // arrived and then stopped) reaches Evaluate.
        var counters = _capture.StageCounters;
        var loopNow = counters.LoopIterations;
        var enqueuedNow = counters.Enqueued;
        var health = CaptureHealthClassifier.Classify(
            framesEverReceived: counters.DeviceFrames > 0 || counters.Captured > 0,
            loopAdvancing: loopNow != _lastLoopIterations,
            enqueuedAdvancing: enqueuedNow != _lastEnqueuedValue);
        _lastLoopIterations = loopNow;
        _lastEnqueuedValue = enqueuedNow;
        // v2.9.2 (Phase 2, item 5): the status header's live-rate line.
        var rateNow = DateTime.UtcNow;
        if (_lastRateUtc != DateTime.MinValue && rateNow > _lastRateUtc)
        {
            var pps = (enqueuedNow - _lastRateEnqueued) / (rateNow - _lastRateUtc).TotalSeconds;
            ThroughputText = string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.RateLine", "Live rate: {0:0} packets/s."),
                Math.Max(0, pps));
        }
        _lastRateEnqueued = enqueuedNow;
        _lastRateUtc = rateNow;
        if (health == CaptureHealth.Producing)
        {
            _noTrafficSinceUtc = null;
            if (_noTrafficSurfaced)
            {
                _noTrafficSurfaced = false;
                SectionError = null;
                _health?.RecordTrafficError(null);
            }
        }
        else if (health == CaptureHealth.NoTrafficOnAdapter)
        {
            _noTrafficSinceUtc ??= DateTime.UtcNow;
            if (!_noTrafficSurfaced &&
                DateTime.UtcNow - _noTrafficSinceUtc.Value >= _watchdog.StallWindow)
            {
                _noTrafficSurfaced = true;
                SectionError = NoTrafficText();
                LogPipelineEvent(
                    "Capture: NoTrafficOnAdapter — the loop is alive but no frame has ever arrived on " +
                    (_capture.ActiveAdapter?.DisplayText ?? _capture.ActiveInterface ?? "?") +
                    ". " + _capture.GetStageSnapshot().Format());
                _health?.RecordTrafficError(SectionError);
            }
        }
        else
        {
            _noTrafficSinceUtc = null;
            var action = _watchdog.Evaluate();
            if (action != PipelineStallAction.None)
                _ = HandleWatchdogActionAsync(action);
        }
        // v2.9.1 (Item 1): while running, log the full stage line every
        // 30 s, so a stall report contains the pipeline's history, not
        // only the moment it died.
        if (DateTime.UtcNow - _lastStageLogUtc >= TimeSpan.FromSeconds(30))
        {
            _lastStageLogUtc = DateTime.UtcNow;
            LogPipelineEvent(
                "Live Traffic " + _capture.GetStageSnapshot().Format() +
                string.Create(CultureInfo.InvariantCulture, $" ui: refreshes={_uiRefreshCount}, lastRows={_lastRefreshRows}"));
        }
        if (IsPaused) return; // display frozen; capture continues in the background
        PacketCount = _capture.Buffer.Count;
        DroppedCount = _capture.Buffer.DroppedCount;
        UpdateStatusFromCapture();
        // v2.9.0 (Part 0, item 2): a hidden section does no list rebuilds.
        if (!IsViewActive) return;
        RefreshPackets();
    }

    /// <summary>v2.9.0 (Part 0, item 1): performs the watchdog's
    /// decision. v2.9.1 (Item 1): Restart is now a TRUE session rebuild
    /// (<see cref="LiveCaptureService.RestartSessionAsync"/> — fresh
    /// buffer/aggregator/guard/attribution and fresh device instances;
    /// the 2.9.0 stop+start reused every one of those and the stall
    /// survived it). GiveUp additionally auto-saves a diagnostics
    /// bundle (stage counters + log tail + session info) to Exports.</summary>
    private async Task HandleWatchdogActionAsync(PipelineStallAction action)
    {
        if (_disposed) return;
        if (action == PipelineStallAction.GiveUp)
        {
            SectionError = L("Str.Vm.Traffic.WatchdogGaveUp",
                "Live Traffic stalled and automatic restarts did not recover it. Try a different adapter in the Adapter list (with a VPN on, pick the VPN adapter or Auto), run the app as administrator, or reinstall Npcap in WinPcap-compatible mode. The stall is recorded in the Diagnostics Log.");
            LogPipelineEvent(
                "Watchdog: Live Traffic kept stalling after repeated restarts; automatic restart is off until capture is restarted manually.");
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — Watchdog gave up on Live Traffic after repeated stalls.", DateTime.Now));
            _health?.RecordTrafficError("Live Traffic stalled repeatedly (watchdog gave up)");
            _ = SaveWatchdogGiveUpBundleAsync();
            return;
        }
        if (_watchdogRestartInFlight) return;
        _watchdogRestartInFlight = true;
        try
        {
            LogPipelineEvent(
                "Watchdog: rebuilding the Live Traffic session (fresh pipeline state). Before: " +
                _capture.GetStageSnapshot().Format());
            await _capture.RestartSessionAsync(ResolveInterface());
            LogPipelineEvent(
                "Watchdog: session rebuilt. After: " + _capture.GetStageSnapshot().Format());
            var recovered = _capture.IsRunning;
            _watchdog.ReportRestarted(recovered);
            _health?.RecordWatchdogEvent(string.Format(CultureInfo.CurrentCulture,
                "{0:HH:mm:ss} — Watchdog restarted Live Traffic after a {1:0} s stall{2}.",
                DateTime.Now, _watchdog.StallWindow.TotalSeconds, recovered ? "" : " (restart failed)"),
                wasRestart: true);
            if (recovered)
            {
                SectionError = null;
                _health?.RecordTrafficError(null);
            }
            else
            {
                UpdateStatusFromCapture();
                SectionError = StatusText;
                _health?.RecordTrafficError(_capture.LastError ?? StatusText);
            }
        }
        catch (Exception ex)
        {
            _watchdog.ReportRestarted(false);
            LogPipelineEvent(
                $"Watchdog restart faulted: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _watchdogRestartInFlight = false;
        }
    }

    /// <summary>v2.9.1 (Item 1e): on watchdog give-up, auto-save the
    /// diagnostics bundle (stage counters + Diagnostics Log tail +
    /// session info) into the Exports run folder, so the failure the
    /// owner reports arrives with its own evidence attached.</summary>
    private async Task SaveWatchdogGiveUpBundleAsync()
    {
        try
        {
            if (_bundle is null) return;
            var run = OutputPaths.NewRunFolder(configuredRoot: _settings.Current.ReportDirectory);
            var section = OutputPaths.EnsureSection(run, ExportSection.Logs);
            var path = Path.Combine(section, string.Create(CultureInfo.InvariantCulture,
                $"watchdog-giveup-{DateTime.Now:yyyyMMdd-HHmmss}.txt"));
            if (await _bundle.SaveBundleToFileAsync(path).ConfigureAwait(true))
            {
                LogPipelineEvent(
                    $"Watchdog: diagnostics bundle saved to {path}");
                OutputPaths.WriteRunManifest(run, "Watchdog give-up diagnostics bundle (Logs section)", AppVersion.Value);
            }
        }
        catch (Exception ex)
        {
            LogPipelineEvent(
                $"Watchdog bundle save failed: {ex.GetType().Name}: {ex.Message}");
        }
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
        // v2.9.2 (Bug 1f): the status line always names the exact
        // adapter in use (description + IP + route/VPN markers).
        if (_capture.ActiveAdapter is { } adapter)
        {
            text += " " + string.Format(CultureInfo.CurrentCulture,
                L("Str.Vm.Traffic.ActiveAdapter", "Adapter: {0}."),
                adapter.DisplayText);
        }
        StatusText = text;
    }

    private void RefreshPackets()
    {
        // v2.9.1 (Item 1): UI consume/render side of the stage line.
        _uiRefreshCount++;
        // v2.6.0: offline mode reads the loaded file (newest first, same
        // window as live); live mode reads the ring buffer as before.
        IReadOnlyList<DecodedPacket> snapshot;
        if (_offlinePackets is not null)
        {
            var newestFirst = new List<DecodedPacket>(Math.Min(SnapshotWindow, _offlinePackets.Count));
            for (var i = _offlinePackets.Count - 1; i >= 0 && newestFirst.Count < SnapshotWindow; i--)
            {
                newestFirst.Add(_offlinePackets[i]);
            }
            snapshot = newestFirst;
        }
        else
        {
            snapshot = _capture.Buffer.Snapshot(SnapshotWindow);
        }
        // v2.7.0 Phase 0.4 instrumentation: the capture-to-display latency
        // of the newest live packet, recorded once per distinct head packet.
        if (_offlinePackets is null && snapshot.Count > 0 &&
            !ReferenceEquals(snapshot[0], _lastLatencyPacket))
        {
            _lastLatencyPacket = snapshot[0];
            _capture.Latency.RecordPacket(snapshot[0], Stopwatch.GetTimestamp());
        }
        var protocol = ProtocolFilter;
        var process = ProcessFilter;
        var address = AddressFilterText;
        var appProtocol = AppProtocolFilter;
        var conversation = _conversationFilter;
        var filtering = PacketListFilter.AnyActive(protocol, process, address, appProtocol, conversation);

        var selectedReference = SelectedPacket?.Packet;
        var desired = new List<PacketRow>(MaxRows);
        var matched = 0;
        foreach (var packet in snapshot)
        {
            string? processName = packet.ProcessName;
            if (_capture.Attribution.TryGetProcess(packet, out var pid, out var name))
                processName = name ?? string.Format(CultureInfo.CurrentCulture, "PID {0}", pid);
            if (filtering && !PacketListFilter.Matches(packet, processName, protocol, process, address, appProtocol, conversation)) continue;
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

        _lastRefreshRows = desired.Count;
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
        SavePcapNgCommand.NotifyCanExecuteChanged();
    }

    private async void OnChartTick(object? sender, EventArgs e)
    {
        if (!IsRunning || IsPaused) return;
        // v2.9.0 (Part 0, item 2): a hidden section does no chart work.
        if (!IsViewActive) return;
        // v2.7.0 Phase 0.4: never overlap chart ticks. The tick awaits
        // enrichment (up to the 2 s reverse-DNS timeout), so without this
        // guard a second tick started while the first was still awaiting —
        // and the first tick's older results could land after the second
        // tick's fresh ones. Skipping is safe: every tick reads a FRESH
        // aggregator snapshot (nothing is cached between ticks), so the
        // next tick publishes strictly newer data.
        // v2.9.0 (Part 0, item 1): the latch must also HEAL. If a tick is
        // somehow still in flight after 15 s (an await that never
        // completes), the flag used to stay set forever and every later
        // tick was skipped — the charts froze permanently while the
        // packet list kept working. Now the stale latch is reset loudly.
        if (_chartTickInFlight)
        {
            if (DateTime.UtcNow - _chartTickStartedUtc <= TimeSpan.FromSeconds(15)) return;
            _chartTickInFlight = false;
            _diagnostics.Add(DiagnosticsCategories.Traffic,
                "Chart refresh was stuck in flight for over 15 s; the tick latch was reset so chart updates resume.");
        }
        _chartTickInFlight = true;
        _chartTickStartedUtc = DateTime.UtcNow;
        var sequence = _chartSequence.Next();
        try
        {
            // v2.6.0: the Conversations view refreshes on the same 1 s cadence;
            // the early return above is what keeps it frozen while paused.
            RefreshConversations();
            var aggregator = _capture.Aggregator;
            Throughput = aggregator.ThroughputSeries(60);
            // v2.8.0 (item 16): accumulate the aggregator's retained hour
            // into the session heatmap history (idempotent merge by
            // bucket timestamp), pruned to a bounded size.
            foreach (var bucket in aggregator.ThroughputSeries(3600))
                _throughputHistory[bucket.Timestamp] = bucket;
            while (_throughputHistory.Count > 172_800) // ~48 h of seconds
                _throughputHistory.Remove(_throughputHistory.Keys.Min());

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
            // v2.9.0 (Part 0, item 1): hard bound on the enrichment
            // await. Each lookup already carries a 2 s timeout, but the
            // tick must never depend on every one of them honouring it —
            // a wedged await here is what latched the chart path shut.
            try
            {
                await RefreshEnrichmentAsync(tops, sequence).WaitAsync(TimeSpan.FromSeconds(10));
                // The enrichment completed within the guard: any
                // earlier timeout episode is over, so a future one
                // may warn again (v3.0.0 §3.5 warn-once latch).
                _enrichmentTimeoutWarned = false;
            }
            catch (TimeoutException)
            {
                // v3.0.0 (§3.5, owner ruling 2026-11-29): warn ONCE
                // per timeout episode instead of once per tick —
                // under a stalled resolver (e.g. DNS through a VPN
                // tunnel) the old text repeated every tick and
                // flooded the Diagnostics Log without adding
                // information. The abandonment itself is unchanged.
                if (!_enrichmentTimeoutWarned)
                {
                    _enrichmentTimeoutWarned = true;
                    _diagnostics.Add(DiagnosticsCategories.Traffic,
                        "Destination enrichment exceeded 10 s and was abandoned for this tick; the next tick retries. (Further occurrences are suppressed until an enrichment completes within the limit.)");
                }
            }
        }
        catch (Exception ex)
        {
            // A chart-tick failure must never escape an async-void handler to
            // the dispatcher (v2.5 audit fix): log the detail; the next tick
            // retries, and enrichment faults surface separately above.
            _diagnostics.Add(DiagnosticsCategories.Traffic, $"Chart refresh faulted: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _chartTickInFlight = false;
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

    private async Task RefreshEnrichmentAsync(IReadOnlyList<DestinationRow> tops, long sequence)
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
            // v2.7.0 Phase 0.4: drop this result when a newer chart tick has
            // already published — an older snapshot must never overwrite a
            // newer one, however long its enrichment took.
            if (!_chartSequence.TryApply(sequence)) return;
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
            // v2.8.0 (item 18): roll the same GeoIP country data up into
            // the country bar-map series (top 10 countries by bytes).
            CountryBars = [.. EnrichedDestinations
                .Where(r => !string.IsNullOrWhiteSpace(r.Country))
                .GroupBy(r => r.Country)
                .Select(g => (Label: g.Key, Value: (double)g.Sum(r => r.Bytes)))
                .OrderByDescending(x => x.Value)
                .Take(10)];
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
        _settings.SettingsChanged -= OnSettingsChangedForRefreshRate;
        _geoCancellation.Cancel();
        _geoCancellation.Dispose();
        _geoDatabase?.Dispose();
        _capture.Dispose();
        GC.SuppressFinalize(this);
    }
}
