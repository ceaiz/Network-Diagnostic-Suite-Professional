using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using SharpPcap;
using SharpPcap.LibPcap;
using LinkLayers = PacketDotNet.LinkLayers;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Streaming live-capture engine for the Traffic Inspector. Mirrors
/// <see cref="PacketCaptureService"/>'s backend strategy — SharpPcap first,
/// Windows raw-socket (SIO_RCVALL, LINKTYPE_RAW) fallback — but instead of
/// writing a file it decodes every frame, attributes it to a process, and
/// feeds <see cref="Buffer"/> and <see cref="Aggregator"/>. Capture problems
/// never throw: they set <see cref="LastError"/> and leave
/// <see cref="IsRunning"/> false. The per-packet path only decodes, matches
/// against the in-memory attribution snapshot, and updates in-memory stores.
/// </summary>
public sealed class LiveCaptureService : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private ILiveDevice? _device;
    private Socket? _socket;
    private HashSet<IPAddress> _localAddresses = [];
    private bool _disposed;

    /// <summary>True while a capture backend is running.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Last capture error, or null when the last start succeeded.</summary>
    public string? LastError { get; private set; }

    /// <summary>"SharpPcap", "RawSocket", or "None".</summary>
    public string? BackendUsed { get; private set; }

    /// <summary>Ring buffer of the most recent decoded packets.</summary>
    public PacketRingBuffer Buffer { get; } = new();

    /// <summary>Live traffic aggregates.</summary>
    public TrafficAggregator Aggregator { get; } = new();

    /// <summary>Process attribution service (owned; started/stopped with capture).</summary>
    public ProcessAttributionService Attribution { get; } = new();

    /// <summary>
    /// Starts capture on the interface identified by an IP, a pcap device
    /// name, or a substring of the device name/description. Idempotent while running.
    /// </summary>
    public async Task StartAsync(string interfaceIpOrName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceIpOrName);
        lock (_gate)
        {
            if (IsRunning) return;
            if (_disposed) return;
        }

        LastError = null;
        BackendUsed = PacketCaptureService.BackendNone;
        RefreshLocalAddresses();
        Attribution.Start();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) { _cts = cts; }

        // Backend 1: SharpPcap.
        var sharpError = TryStartSharpPcap(interfaceIpOrName, cts);
        if (sharpError is null)
        {
            BackendUsed = PacketCaptureService.BackendSharpPcap;
            lock (_gate) { IsRunning = true; }
            return;
        }

        // Backend 2: Windows raw socket.
        var rawError = TryStartRawSocket(interfaceIpOrName, cts);
        if (rawError is null)
        {
            BackendUsed = PacketCaptureService.BackendRawSocket;
            lock (_gate) { IsRunning = true; }
            return;
        }

        LastError = $"Live capture failed. SharpPcap: {sharpError}. Raw socket: {rawError}.";
        Attribution.Stop();
        cts.Dispose();
        lock (_gate)
        {
            _cts = null;
            IsRunning = false;
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>Stops capture and attribution polling. Idempotent.</summary>
    public async Task StopAsync()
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
        }

        try { cts?.Cancel(); } catch (ObjectDisposedException) { /* already gone */ }
        try { _device?.StopCapture(); } catch (Exception) { /* best effort */ }
        try { _device?.Close(); } catch (Exception) { /* best effort */ }
        _device = null;
        try { _socket?.Close(); } catch (Exception) { /* best effort */ }
        _socket = null;

        if (task is not null)
        {
            try { await task.ConfigureAwait(false); }
            catch (Exception) { /* capture loop faults are surfaced via LastError, not thrown */ }
        }
        Attribution.Stop();
        cts?.Dispose();
    }

    private string? TryStartSharpPcap(string interfaceIpOrName, CancellationTokenSource cts)
    {
        try
        {
            var device = SelectPcapDevice(interfaceIpOrName, out var error);
            if (device is null) return error;
            device.Open(new DeviceConfiguration { Mode = DeviceModes.Promiscuous, ReadTimeout = 500 });
            _device = device;
            _captureTask = Task.Run(() => PcapLoop(device, cts.Token), CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            try { _device?.Close(); } catch (Exception) { /* best effort */ }
            _device = null;
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    private void PcapLoop(ILiveDevice device, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            GetPacketStatus status;
            PacketCapture capture;
            try
            {
                status = device.GetNextPacket(out capture);
            }
            catch (Exception ex)
            {
                LastError = $"{ex.GetType().Name}: {ex.Message}";
                return;
            }
            if (status != GetPacketStatus.PacketRead) continue;
            var raw = capture.GetPacket();
            if (raw?.Data is null || raw.Data.Length == 0) continue;
            var kind = raw.LinkLayerType == LinkLayers.Raw ? LinkFrameKind.RawIp : LinkFrameKind.Ethernet;
            var timestamp = DateTimeOffset.FromUnixTimeSeconds((long)raw.Timeval.Seconds)
                .AddMicroseconds((long)raw.Timeval.MicroSeconds);
            HandleFrame(raw.Data, kind, timestamp);
        }
    }

    private string? TryStartRawSocket(string interfaceIpOrName, CancellationTokenSource cts)
    {
        if (!OperatingSystem.IsWindows())
        {
            return $"the raw-socket fallback requires Windows; this host runs {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";
        }
        if (!IPAddress.TryParse(interfaceIpOrName.Trim(), out var bindAddress))
        {
            return $"the raw-socket fallback needs a local interface IP address, but '{interfaceIpOrName}' is not an IP address";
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
            return $"{ex.GetType().Name}: {ex.Message}";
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
            socket.ReceiveTimeout = 500;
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
                // Copy out of the reusable buffer before decoding (decoder keeps no span,
                // but HandleFrame is synchronous so the span is safe as-is).
                HandleFrame(buffer.AsSpan(0, received), LinkFrameKind.RawIp, DateTimeOffset.UtcNow);
            }
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name}: {ex.Message} (raw sockets usually require an elevated/admin process)";
            lock (_gate) { IsRunning = false; }
        }
        finally
        {
            _socket = null;
        }
    }

    private void HandleFrame(ReadOnlySpan<byte> frame, LinkFrameKind kind, DateTimeOffset timestamp)
    {
        // Copy: SharpPcap may reuse its internal buffer for the next packet.
        var copy = frame.ToArray();
        var packet = PacketDecoder.Decode(copy, kind, timestamp, IsLocalAddress);
        if (packet is null) return;
        string? processName = null;
        if (Attribution.TryGetProcess(packet, out _, out var name))
        {
            processName = name;
        }
        Buffer.Add(packet);
        Aggregator.Observe(packet, processName);
    }

    private bool IsLocalAddress(IPAddress ip) => _localAddresses.Contains(ip);

    private void RefreshLocalAddresses()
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
        _localAddresses = set;
    }

    private static ILiveDevice? SelectPcapDevice(string interfaceIpOrName, out string error)
    {
        CaptureDeviceList devices;
        try
        {
            devices = CaptureDeviceList.Instance;
        }
        catch (Exception ex)
        {
            error = $"no pcap driver available ({ex.GetType().Name}: {ex.Message}); install Npcap on Windows or libpcap on Linux/macOS";
            return null;
        }

        if (devices is null || devices.Count == 0)
        {
            error = "no capture devices found — the Npcap/libpcap driver may not be installed or running";
            return null;
        }

        var wanted = interfaceIpOrName.Trim();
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

        error = $"no capture device matches '{wanted}' ({devices.Count} device(s) available)";
        return null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Synchronous best-effort stop; StopAsync is the preferred path.
        try
        {
            _cts?.Cancel();
            _device?.Close();
            _socket?.Close();
        }
        catch (Exception) { /* best effort */ }
        Attribution.Dispose();
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
