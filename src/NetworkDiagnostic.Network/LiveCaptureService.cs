using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using SharpPcap;
using SharpPcap.LibPcap;
using LinkLayers = PacketDotNet.LinkLayers;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Why a live-capture start (or a running capture) failed. The UI maps each
/// kind to a plain localized message; the technical detail travels separately
/// in <see cref="LiveCaptureService.LastErrorDetail"/> for the diagnostics log.
/// </summary>
public enum CaptureFailureKind
{
    /// <summary>No failure.</summary>
    None,
    /// <summary>No pcap driver (Npcap/libpcap) is installed or running.</summary>
    DriverMissing,
    /// <summary>The pcap driver reported no capture devices.</summary>
    NoDevices,
    /// <summary>The requested interface matched no capture device.</summary>
    InterfaceNotFound,
    /// <summary>The requested interface value cannot be used (not an IP, not a device).</summary>
    InvalidInterface,
    /// <summary>The raw-socket fallback needs an elevated (administrator) process.</summary>
    ElevationRequired,
    /// <summary>Capture is not supported on this platform.</summary>
    UnsupportedPlatform,
    /// <summary>Any other backend failure; see the detail text.</summary>
    BackendError,
}

/// <summary>
/// Streaming live-capture engine for the Traffic Inspector. Mirrors
/// <see cref="PacketCaptureService"/>'s backend strategy — SharpPcap first,
/// Windows raw-socket (SIO_RCVALL, LINKTYPE_RAW) fallback — but instead of
/// writing a file it decodes every frame, attributes it to a process, and
/// feeds <see cref="Buffer"/> and <see cref="Aggregator"/>. Capture problems
/// never throw: they set <see cref="FailureKind"/>/<see cref="LastErrorDetail"/>
/// and leave <see cref="IsRunning"/> false. The per-packet path only decodes,
/// matches against the in-memory attribution snapshot, and updates in-memory stores.
/// </summary>
public sealed class LiveCaptureService : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private ILiveDevice? _device;
    private Socket? _socket;
    // v2.9.0 CI fix: the local-address set is populated at construction,
    // not only in StartCapture — IngestFrame is a public pipeline entry
    // (offline replay, end-to-end tests), and direction detection must
    // not depend on a capture having been started first.
    private HashSet<IPAddress> _localAddresses = CollectLocalAddresses();
    private bool _disposed;

    /// <summary>True while a capture backend is running.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Last capture error (technical detail), or null when the last start succeeded.
    /// Kept for the diagnostics log; the UI displays <see cref="FailureKind"/> instead.</summary>
    public string? LastError { get; private set; }

    /// <summary>Technical detail of the last failure (exception text, backend
    /// responses) for the diagnostics log. May be identical to <see cref="LastError"/>.</summary>
    public string? LastErrorDetail { get; private set; }

    /// <summary>Classified reason the last start/capture failed; None on success.</summary>
    public CaptureFailureKind FailureKind { get; private set; } = CaptureFailureKind.None;

    /// <summary>The interface value capture actually bound to (after any
    /// auto-selection), or null when not running.</summary>
    public string? ActiveInterface { get; private set; }

    /// <summary>True when the requested interface was unusable and the active
    /// adapter was auto-selected instead of failing the start.</summary>
    public bool InterfaceAutoSelected { get; private set; }

    /// <summary>"SharpPcap", "RawSocket", or "None".</summary>
    public string? BackendUsed { get; private set; }

    // v2.9.1 (Item 1): the per-session pipeline state is held in fields
    // behind the same public properties, because the watchdog rebuild
    // (RestartSessionAsync) SWAPS it for fresh instances. In 2.9.0 these
    // were get-only auto-properties created once per process: a
    // "restart" stopped and re-opened the SAME buffer, aggregator,
    // guard, attribution service and — via the CaptureDeviceList
    // singleton — the same device object, so whatever state the stall
    // lived in survived every restart and the pipeline only ever
    // recovered on a full app restart (the owner's exact report).
    private PacketRingBuffer _buffer = new();
    private TrafficAggregator _aggregator = new();
    private PacketIngestGuard _ingestGuard = new();
    private ProcessAttributionService _attribution = new();
    private int _sessionGeneration;

    /// <summary>v2.7.1: per-packet fault containment for the capture loops
    /// (see <see cref="PacketIngestGuard"/>). Exposed so the Inspector and
    /// the System Status page can report ingest errors instead of the
    /// capture failing silently. The instance is per-session: a session
    /// rebuild replaces it (read the property per use, never cache it).</summary>
    public PacketIngestGuard IngestGuard => Volatile.Read(ref _ingestGuard);

    /// <summary>Ring buffer of the most recent decoded packets
    /// (per-session instance — see <see cref="IngestGuard"/>).</summary>
    public PacketRingBuffer Buffer => Volatile.Read(ref _buffer);

    /// <summary>Live traffic aggregates (per-session instance).</summary>
    public TrafficAggregator Aggregator => Volatile.Read(ref _aggregator);

    /// <summary>Process attribution service (owned; started/stopped with
    /// capture; per-session instance).</summary>
    public ProcessAttributionService Attribution => Volatile.Read(ref _attribution);

    /// <summary>v2.9.1 (Item 1): lifetime per-stage pipeline counters
    /// (device → captured → decoded → attributed → enqueued →
    /// aggregated). Lifetime on purpose: they stay monotonic across
    /// session rebuilds, which is what the watchdog's progress feed
    /// needs — the per-session buffer count it used in 2.9.0 froze at
    /// the dead session's total and would reset on a rebuild.</summary>
    public PipelineStageCounters StageCounters { get; } = new();

    /// <summary>How many times the pipeline state has been rebuilt by
    /// <see cref="RestartSessionAsync"/> (0 = the construction state).
    /// Appears in every stage-counter log line so a stall report shows
    /// which session generation died.</summary>
    public int SessionGeneration => Volatile.Read(ref _sessionGeneration);

    /// <summary>Snapshots every pipeline stage for the Diagnostics Log /
    /// diagnostics bundle (v2.9.1, Item 1): when production stops, this
    /// line alone shows which stage stopped.</summary>
    public PipelineStageSnapshot GetStageSnapshot() =>
        StageCounters.Snapshot(SessionGeneration, BackendUsed,
            Buffer.Count, Buffer.DroppedCount, IngestGuard.TotalErrors);

    /// <summary>ETW DNS-Client observation collector (v2.9.0, Part B
    /// item 8; owned; started/stopped with capture, best-effort — an
    /// unavailable collector never affects capture).</summary>
    public DnsClientEtwCollector DnsEtw { get; } = new();

    /// <summary>Capture-to-display latency tracker (v2.7.0 Phase 0.4).
    /// Packets are stamped with a monotonic capture time in
    /// <c>HandleFrame</c>; consumers record the consume-side delta.</summary>
    public PipelineLatencyTracker Latency { get; } = new();

    /// <summary>
    /// Starts capture on the interface identified by an IP, a pcap device
    /// name, or a substring of the device name/description. Idempotent while running.
    /// When the requested value is not an IP address and neither backend can
    /// use it (e.g. the user typed a host name such as "soft98.ir" into the
    /// Interface field), the active adapter is auto-selected and the start is
    /// retried once with its address instead of failing outright.
    /// </summary>
    public async Task StartAsync(string interfaceIpOrName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceIpOrName);
        lock (_gate)
        {
            if (IsRunning) return;
            if (_disposed)
            {
                FailureKind = CaptureFailureKind.BackendError;
                LastError = LastErrorDetail = "the capture service has been disposed";
                return;
            }
        }

        LastError = null;
        LastErrorDetail = null;
        FailureKind = CaptureFailureKind.None;
        InterfaceAutoSelected = false;
        ActiveInterface = null;
        BackendUsed = PacketCaptureService.BackendNone;
        RefreshLocalAddresses();
        Attribution.Start();
        // v2.9.0 (Part B, item 8): ETW DNS observation alongside capture —
        // best-effort; Start() never throws and reports via UnavailableReason.
        DnsEtw.Start();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) { _cts = cts; }

        var failure = TryStartOn(interfaceIpOrName, cts, out var backend);
        if (failure is null)
        {
            BackendUsed = backend;
            ActiveInterface = interfaceIpOrName;
            lock (_gate) { IsRunning = true; }
            return;
        }

        // Auto-select retry: only meaningful when the requested value is not
        // itself an IP address (a wrong-but-parseable IP is a real error).
        if (!IPAddress.TryParse(interfaceIpOrName.Trim(), out _))
        {
            var auto = ResolveDefaultInterface();
            if (!string.Equals(auto, interfaceIpOrName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var retryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var retryFailure = TryStartOn(auto, retryCts, out var retryBackend);
                if (retryFailure is null)
                {
                    cts.Dispose();
                    lock (_gate) { _cts = retryCts; }
                    BackendUsed = retryBackend;
                    ActiveInterface = auto;
                    InterfaceAutoSelected = true;
                    lock (_gate) { IsRunning = true; }
                    return;
                }
                retryCts.Dispose();
                failure = retryFailure;
            }
        }

        FailureKind = failure.Value.Kind;
        LastError = LastErrorDetail = failure.Value.Detail;
        Attribution.Stop();
        cts.Dispose();
        lock (_gate)
        {
            _cts = null;
            IsRunning = false;
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private readonly record struct CaptureFailure(CaptureFailureKind Kind, string Detail);

    /// <summary>Tries SharpPcap, then the raw-socket fallback, on one interface value.</summary>
    private CaptureFailure? TryStartOn(string interfaceIpOrName, CancellationTokenSource cts, out string backend)
    {
        backend = PacketCaptureService.BackendNone;
        var sharpError = TryStartSharpPcap(interfaceIpOrName, cts);
        if (sharpError is null)
        {
            backend = PacketCaptureService.BackendSharpPcap;
            return null;
        }

        var rawError = TryStartRawSocket(interfaceIpOrName, cts);
        if (rawError is null)
        {
            backend = PacketCaptureService.BackendRawSocket;
            return null;
        }

        // Prefer the raw-socket failure kind when it is the actionable one
        // (invalid value, elevation, platform); otherwise report SharpPcap's.
        var kind = rawError.Value.Kind is CaptureFailureKind.InvalidInterface
            or CaptureFailureKind.ElevationRequired or CaptureFailureKind.UnsupportedPlatform
            ? rawError.Value.Kind
            : sharpError.Value.Kind;
        return new CaptureFailure(kind,
            $"SharpPcap: {sharpError.Value.Detail} Raw socket: {rawError.Value.Detail}");
    }

    /// <summary>
    /// The default capture interface: the first up, non-loopback IPv4 address,
    /// or loopback when no such interface exists. Used when the user's
    /// Interface field is empty or unusable.
    /// </summary>
    public static string ResolveDefaultInterface()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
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

    /// <summary>Stops capture and attribution polling. Idempotent.
    /// v2.9.1 (Item 1): the capture-task wait is BOUNDED (5 s). Before,
    /// StopAsync awaited the loop task with no timeout: a loop wedged
    /// inside a frame handler would hang the stop — and with it the
    /// watchdog's restart — forever. A loop that does not exit in time
    /// is abandoned: it holds a closed device/socket and no session
    /// state (a rebuild swaps every instance it could touch).</summary>
    public Task StopAsync() => StopCoreAsync(TimeSpan.FromSeconds(5));

    private async Task StopCoreAsync(TimeSpan taskTimeout)
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_gate)
        {
            if (!IsRunning && _captureTask is null) return;
            cts = _cts;
            task = _captureTask;
            _cts = null;
            _captureTask = null;
            IsRunning = false;
            ActiveInterface = null;
        }

        try { cts?.Cancel(); } catch (ObjectDisposedException) { /* already gone */ }
        try { _device?.StopCapture(); } catch (Exception) { /* best effort */ }
        try { _device?.Close(); } catch (Exception) { /* best effort */ }
        _device = null;
        try { _socket?.Close(); } catch (Exception) { /* best effort */ }
        _socket = null;

        if (task is not null)
        {
            try { await task.WaitAsync(taskTimeout).ConfigureAwait(false); }
            catch (Exception) { /* timeout (abandoned loop) or a loop fault — faults are surfaced via LastError, not thrown */ }
        }
        Attribution.Stop();
        DnsEtw.Stop();
        cts?.Dispose();
    }

    /// <summary>
    /// v2.9.1 (Item 1): a TRUE session rebuild — what the pipeline
    /// watchdog's restart now performs. The 2.9.0 restart was stop+start
    /// on the same service: the same ring buffer, aggregator, ingest
    /// guard and attribution service, and the same device object out of
    /// the process-lifetime <see cref="CaptureDeviceList"/> singleton
    /// (StopAsync closes that shared instance; StartAsync re-opened the
    /// very same object). If the stall lived in any of that state, the
    /// restart re-opened the wedged state verbatim — matching the
    /// owner's log exactly: the produced count froze at ~443 across
    /// every restart and only a full app restart (new process, new
    /// everything) recovered. This rebuild instead:
    /// 1. stops the old session with a bounded wait (a wedged loop is
    ///    abandoned, never awaited forever);
    /// 2. replaces the buffer, aggregator, ingest guard and attribution
    ///    service with fresh instances and disposes the old attribution;
    /// 3. refreshes the capture device list so device selection returns
    ///    NEW device instances (a fresh native handle on Open);
    /// 4. starts capture again on the requested interface.
    /// The lifetime stage counters are NOT reset: production progress
    /// stays monotonic across the rebuild.
    /// </summary>
    public async Task RestartSessionAsync(string interfaceIpOrName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceIpOrName);
        await StopCoreAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        var oldBuffer = Volatile.Read(ref _buffer);
        var oldAttribution = Volatile.Read(ref _attribution);
        Volatile.Write(ref _buffer, new PacketRingBuffer(oldBuffer.Capacity));
        Volatile.Write(ref _aggregator, new TrafficAggregator());
        Volatile.Write(ref _ingestGuard, new PacketIngestGuard());
        Volatile.Write(ref _attribution, new ProcessAttributionService());
        Interlocked.Increment(ref _sessionGeneration);
        try { oldAttribution.Stop(); } catch (Exception) { /* best effort */ }
        try { oldAttribution.Dispose(); } catch (Exception) { /* best effort */ }

        RefreshCaptureDeviceList();
        await StartAsync(interfaceIpOrName, ct).ConfigureAwait(false);
    }

    /// <summary>Re-enumerates the pcap device list so the next start
    /// selects fresh device instances instead of the process-cached
    /// objects a stop just closed. Best-effort: enumeration problems
    /// surface through the normal start-failure path instead.</summary>
    private static void RefreshCaptureDeviceList()
    {
        try { CaptureDeviceList.Instance.Refresh(); }
        catch (Exception) { /* best effort — SelectPcapDevice classifies real driver problems */ }
    }

    private CaptureFailure? TryStartSharpPcap(string interfaceIpOrName, CancellationTokenSource cts)
    {
        try
        {
            var device = SelectPcapDevice(interfaceIpOrName, out var error, out var kind);
            if (device is null) return new CaptureFailure(kind, error);
            device.Open(new DeviceConfiguration { Mode = DeviceModes.Promiscuous, ReadTimeout = 500 });
            _device = device;
            _captureTask = Task.Run(() => PcapLoop(device, cts.Token), CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            try { _device?.Close(); } catch (Exception) { /* best effort */ }
            _device = null;
            return new CaptureFailure(CaptureFailureKind.BackendError, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void PcapLoop(ILiveDevice device, CancellationToken ct)
    {
        // v2.7.1 safety net: ANY escape from this loop other than a
        // cancellation must end capture VISIBLY (LastError + IsRunning
        // false). Before the hotfix an exception here faulted the loop
        // task unobserved and the service reported IsRunning forever
        // behind a dead loop — a permanently blank, error-free Inspector.
        try
        {
            PcapLoopCore(device, ct);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                FailureKind = CaptureFailureKind.BackendError;
                LastError = LastErrorDetail = $"{ex.GetType().Name}: {ex.Message}";
                lock (_gate) { IsRunning = false; }
            }
        }
    }

    private void PcapLoopCore(ILiveDevice device, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            GetPacketStatus status;
            PacketCapture capture;
            StageCounters.RecordLoopIteration();
            try
            {
                status = device.GetNextPacket(out capture);
            }
            catch (Exception ex)
            {
                // The backend died mid-capture: the service must not keep
                // reporting IsRunning with a dead loop behind it (v2.5 audit).
                if (!ct.IsCancellationRequested)
                {
                    FailureKind = CaptureFailureKind.BackendError;
                    LastError = LastErrorDetail = $"{ex.GetType().Name}: {ex.Message}";
                    lock (_gate) { IsRunning = false; }
                }
                return;
            }
            if (status != GetPacketStatus.PacketRead) continue;
            var raw = capture.GetPacket();
            if (raw?.Data is null || raw.Data.Length == 0) continue;
            StageCounters.RecordDeviceFrame();
            var kind = MapLinkKind(raw.LinkLayerType);
            var timestamp = DateTimeOffset.FromUnixTimeSeconds((long)raw.Timeval.Seconds)
                .AddMicroseconds((long)raw.Timeval.MicroSeconds);
            // v2.7.1: per-packet processing is guarded. Before the hotfix a
            // throw here faulted this loop's task; the fault was never
            // observed or logged and IsRunning stayed true — the Inspector
            // sat permanently empty with no error (the v2.7.0 regression).
            // Now an isolated failure is counted and skipped, and a run of
            // failures stops capture VISIBLY via LastError.
            if (!IngestGuard.TryRun(() => HandleFrame(raw.Data, kind, timestamp)))
            {
                FailureKind = CaptureFailureKind.BackendError;
                LastError = LastErrorDetail =
                    $"Packet processing failed {PacketIngestGuard.MaxConsecutiveErrors} times in a row (first: {IngestGuard.FirstError})";
                lock (_gate) { IsRunning = false; }
                return;
            }
        }
    }

    /// <summary>
    /// Maps a pcap link type to a decoder frame kind. Drivers report raw IP
    /// under two different values — LINKTYPE_RAW (101, <see cref="LinkLayers.Raw"/>)
    /// and DLT_RAW (12, <see cref="LinkLayers.RawLegacy"/>) — and both must be
    /// honoured; v2.4.0 checked only 101, so DLT_RAW frames were parsed as
    /// Ethernet and rendered as MAC-like hex strings of the IP header.
    /// DLT_NULL/DLT_LOOP carry a 4-byte family header before the IP packet.
    /// </summary>
    public static LinkFrameKind MapLinkKind(LinkLayers link) => link switch
    {
        LinkLayers.Raw or LinkLayers.RawLegacy => LinkFrameKind.RawIp,
        LinkLayers.Null or LinkLayers.Loop => LinkFrameKind.NullHeader,
        _ => LinkFrameKind.Ethernet,
    };

    private CaptureFailure? TryStartRawSocket(string interfaceIpOrName, CancellationTokenSource cts)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CaptureFailure(CaptureFailureKind.UnsupportedPlatform,
                $"the raw-socket fallback requires Windows; this host runs {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        }
        if (!IPAddress.TryParse(interfaceIpOrName.Trim(), out var bindAddress))
        {
            return new CaptureFailure(CaptureFailureKind.InvalidInterface,
                $"the raw-socket fallback needs a local interface IP address, but '{interfaceIpOrName}' is not an IP address");
        }
        try
        {
            if (OperatingSystem.IsWindows())
            {
                _captureTask = StartRawSocketLoop(bindAddress, cts.Token);
            }
            return null;
        }
        catch (Exception ex)
        {
            return new CaptureFailure(CaptureFailureKind.BackendError, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    [SupportedOSPlatform("windows")]
    private Task StartRawSocketLoop(IPAddress bindAddress, CancellationToken ct) =>
        Task.Run(() => RawSocketLoopAsync(bindAddress, ct), CancellationToken.None);

    [SupportedOSPlatform("windows")]
    private async Task RawSocketLoopAsync(IPAddress bindAddress, CancellationToken ct)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
            _socket = socket;
            socket.Bind(new IPEndPoint(bindAddress, 0));
            socket.IOControl(IOControlCode.ReceiveAll, BitConverter.GetBytes(1), null);
            var buffer = new byte[65535];
            while (!ct.IsCancellationRequested)
            {
                int received;
                try
                {
                    received = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, ct).ConfigureAwait(false);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                {
                    continue;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                if (received <= 0) continue;
                StageCounters.RecordDeviceFrame();
                // Copy out of the reusable buffer before decoding (decoder keeps no span,
                // but HandleFrame is synchronous so the span is safe as-is).
                // v2.7.1: same per-packet guard as the SharpPcap loop — one
                // bad packet must not kill the whole capture.
                if (!IngestGuard.TryRun(() => HandleFrame(buffer.AsSpan(0, received), LinkFrameKind.RawIp, DateTimeOffset.UtcNow)))
                {
                    FailureKind = CaptureFailureKind.BackendError;
                    LastError = LastErrorDetail =
                        $"Packet processing failed {PacketIngestGuard.MaxConsecutiveErrors} times in a row (first: {IngestGuard.FirstError})";
                    lock (_gate) { IsRunning = false; }
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                FailureKind = ex is SocketException { SocketErrorCode: SocketError.AccessDenied }
                    ? CaptureFailureKind.ElevationRequired
                    : CaptureFailureKind.BackendError;
                LastError = LastErrorDetail =
                    $"{ex.GetType().Name}: {ex.Message} (raw sockets usually require an elevated/admin process)";
                lock (_gate) { IsRunning = false; }
            }
        }
        finally
        {
            _socket = null;
        }
    }

    /// <summary>
    /// Ingests one captured frame through the real pipeline — decode →
    /// attribution → ring buffer → aggregator. This is the exact entry
    /// point both capture loops funnel through (behind
    /// <see cref="IngestGuard"/>); it is public so end-to-end tests and
    /// offline replay drive the genuine pipeline with synthetic frames.
    /// </summary>
    public void IngestFrame(byte[] frame, LinkFrameKind kind, DateTimeOffset timestamp) =>
        HandleFrame(frame, kind, timestamp);

    private void HandleFrame(ReadOnlySpan<byte> frame, LinkFrameKind kind, DateTimeOffset timestamp)
    {
        // v2.9.1 (Item 1): every stage transition is counted, so a stall
        // report shows exactly where production stopped (device /
        // decode / attribution / buffer / aggregator).
        StageCounters.RecordCaptured();
        // v2.7.0: monotonic stamp at frame arrival, before any decode work,
        // so capture-to-display latency covers the whole in-process pipeline.
        var captureTicks = Stopwatch.GetTimestamp();
        // Copy: SharpPcap may reuse its internal buffer for the next packet.
        var copy = frame.ToArray();
        // PacketDecoder.Decode already retained the raw frame bytes and the
        // effective link kind on the packet (v2.6.0) — both capture backends
        // funnel through here, so SharpPcap and the raw-socket fallback
        // populate them identically.
        var packet = PacketDecoder.Decode(copy, kind, timestamp, IsLocalAddress);
        if (packet is null)
        {
            StageCounters.RecordDecodeDropped();
            return;
        }
        StageCounters.RecordDecoded();
        packet = packet with { MonotonicCaptureTicks = captureTicks };
        // v2.7.0: classify every packet — a real process, System (PID 0/4),
        // or Unavailable when owner tables cannot be read — so no packet is
        // silently lumped or lost. Unknown keeps a null name (the aggregator
        // buckets it as "Unknown", its historical label).
        var attribution = Attribution.ResolveAttribution(packet);
        StageCounters.RecordAttributed();
        string? processName = attribution.Kind == AttributionKind.Unknown ? null : attribution.DisplayName;
        if (processName is not null)
        {
            // Store the attribution on the packet itself so conversation
            // aggregation over a buffer snapshot can report the top process.
            packet = packet with { ProcessName = processName };
        }
        Buffer.Add(packet);
        StageCounters.RecordEnqueued();
        Aggregator.Observe(packet, processName);
        StageCounters.RecordAggregated();
    }

    private bool IsLocalAddress(IPAddress ip) => _localAddresses.Contains(ip);

    private void RefreshLocalAddresses() => _localAddresses = CollectLocalAddresses();

    private static HashSet<IPAddress> CollectLocalAddresses()
    {
        var set = new HashSet<IPAddress> { IPAddress.Loopback, IPAddress.IPv6Loopback };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    set.Add(ua.Address);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Loopback-only direction detection is an acceptable degradation.
        }
        return set;
    }

    /// <summary>Result of a read-only capture-driver probe (v2.7.0, System
    /// Status page): whether the pcap driver answered, its version string,
    /// and how many capture devices it reports.</summary>
    public sealed record CaptureDriverStatus(bool Available, string? Version, int DeviceCount, string? Error);

    /// <summary>
    /// Probes the pcap driver exactly the way a capture start does — via
    /// SharpPcap's <see cref="CaptureDeviceList"/> (the same detection
    /// <see cref="SelectPcapDevice"/> classifies as DriverMissing /
    /// NoDevices) — plus the libpcap version string. Never throws: any
    /// failure is reported in the returned status.
    /// </summary>
    public static CaptureDriverStatus ProbeDriver()
    {
        try
        {
            var devices = CaptureDeviceList.Instance;
            var count = devices?.Count ?? 0;
            string? version = null;
            try { version = Pcap.Version; } catch (Exception) { /* version is best-effort */ }
            return count > 0
                ? new CaptureDriverStatus(true, version, count, null)
                : new CaptureDriverStatus(false, version, 0,
                    "no capture devices found — the Npcap/libpcap driver may not be installed or running");
        }
        catch (Exception ex)
        {
            return new CaptureDriverStatus(false, null, 0,
                $"no pcap driver available ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private static ILiveDevice? SelectPcapDevice(string interfaceIpOrName, out string error, out CaptureFailureKind kind)
    {
        CaptureDeviceList devices;
        try
        {
            devices = CaptureDeviceList.Instance;
        }
        catch (Exception ex)
        {
            kind = CaptureFailureKind.DriverMissing;
            error = $"no pcap driver available ({ex.GetType().Name}: {ex.Message}); install Npcap on Windows or libpcap on Linux/macOS";
            return null;
        }

        if (devices is null || devices.Count == 0)
        {
            kind = CaptureFailureKind.NoDevices;
            error = "no capture devices found — the Npcap/libpcap driver may not be installed or running";
            return null;
        }

        var wanted = interfaceIpOrName.Trim();
        kind = CaptureFailureKind.None;
        if (wanted.Length == 0)
        {
            error = string.Empty;
            return devices[0];
        }

        var isIp = IPAddress.TryParse(wanted, out var wantedIp);
        foreach (var candidate in devices)
        {
            if (string.Equals(candidate.Name, wanted, StringComparison.OrdinalIgnoreCase)) { error = string.Empty; return candidate; }
            if (isIp && candidate is LibPcapLiveDevice live && live.Addresses is not null &&
                live.Addresses.Any(a => wantedIp!.Equals(a.Addr?.ipAddress))) { error = string.Empty; return candidate; }
        }
        foreach (var candidate in devices)
        {
            if ((candidate.Name?.Contains(wanted, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (candidate.Description?.Contains(wanted, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                error = string.Empty;
                return candidate;
            }
        }

        kind = CaptureFailureKind.InterfaceNotFound;
        error = $"no capture device matches '{wanted}' ({devices.Count} device(s) available)";
        return null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Synchronous best-effort stop; StopAsync is the preferred path.
        // v2.9.0 (Part C, finding 26): the teardown used to dispose the
        // CTS and the attribution service immediately, under a capture
        // loop that might still be blocked in a receive — the loop then
        // ran against disposed state and only its own catch contained
        // it. Now the loop gets the same ordered shutdown as StopAsync:
        // cancel, close the device/socket (which unblocks the receive),
        // then a BOUNDED wait for the loop before disposing anything.
        Task? task;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _cts;
            task = _captureTask;
            _cts = null;
            _captureTask = null;
            IsRunning = false;
            ActiveInterface = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { /* already gone */ }
        try { _device?.StopCapture(); } catch (Exception) { /* best effort */ }
        try { _device?.Close(); } catch (Exception) { /* best effort */ }
        _device = null;
        try { _socket?.Close(); } catch (Exception) { /* best effort */ }
        _socket = null;
        if (task is not null)
        {
            try { task.Wait(TimeSpan.FromSeconds(2)); }
            catch (Exception) { /* capture loop faults are surfaced via LastError, not thrown */ }
        }
        Attribution.Dispose();
        DnsEtw.Dispose();
        try { cts?.Dispose(); } catch (ObjectDisposedException) { /* already gone */ }
        GC.SuppressFinalize(this);
    }
}
