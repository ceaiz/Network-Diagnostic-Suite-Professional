using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using SharpPcap;
using SharpPcap.LibPcap;
using LinkLayers = PacketDotNet.LinkLayers;

namespace NetworkDiagnostic.Network;

/// <summary>Outcome of a bounded packet capture (v2.0.0).</summary>
/// <param name="PacketsWritten">Packets stored in the output file.</param>
/// <param name="BytesWritten">Total file size in bytes, PCAP headers included.</param>
/// <param name="FilePath">The output path as supplied by the caller.</param>
/// <param name="Error">Null on success; otherwise why the capture failed (or a
/// warning when a fallback backend had to be used).</param>
/// <param name="BackendUsed">"SharpPcap", "RawSocket", or "None" when no backend ran.</param>
public sealed record CaptureResult(
    int PacketsWritten, long BytesWritten, string FilePath, string? Error, string BackendUsed);

/// <summary>
/// Simple bounded packet capture (v2.0.0) writing classic PCAP via
/// <see cref="PcapWriter"/>. The primary backend is SharpPcap, which needs a
/// native pcap driver at runtime — Npcap on Windows (libpcap elsewhere). When
/// no pcap device/driver is available, the service falls back to a Windows
/// raw socket bound to the chosen interface IP with SIO_RCVALL, storing bare
/// IP packets as LINKTYPE_RAW. Every failure mode — missing driver, missing
/// privileges, unknown interface, unsupported OS for the fallback — is
/// reported through <see cref="CaptureResult.Error"/>; this service never
/// throws for a capture problem (only for a null path argument).
/// Captures are always bounded by both a duration and a packet count, each
/// clamped to a sane range (<see cref="ClampSeconds"/> / <see cref="ClampPackets"/>).
/// </summary>
public sealed class PacketCaptureService
{
    /// <summary>Backend name reported when SharpPcap performed the capture.</summary>
    public const string BackendSharpPcap = "SharpPcap";
    /// <summary>Backend name reported when the Windows raw-socket fallback performed the capture.</summary>
    public const string BackendRawSocket = "RawSocket";
    /// <summary>Backend name reported when no backend could run.</summary>
    public const string BackendNone = "None";

    /// <summary>Smallest allowed capture duration, seconds.</summary>
    public const int MinSeconds = 1;
    /// <summary>Largest allowed capture duration, seconds.</summary>
    public const int MaxSeconds = 300;
    /// <summary>Smallest allowed packet bound.</summary>
    public const int MinPackets = 1;
    /// <summary>Largest allowed packet bound.</summary>
    public const int MaxPackets = 100_000;

    /// <summary>Clamps a requested duration to 1–300 seconds.</summary>
    public static int ClampSeconds(int seconds) => Math.Clamp(seconds, MinSeconds, MaxSeconds);

    /// <summary>Clamps a requested packet bound to 1–100,000 packets.</summary>
    public static int ClampPackets(int packets) => Math.Clamp(packets, MinPackets, MaxPackets);

    /// <summary>
    /// Captures up to <paramref name="maxPackets"/> packets for at most
    /// <paramref name="maxSeconds"/> seconds on the interface identified by
    /// <paramref name="interfaceIpOrName"/> (a local IP address, a pcap device
    /// name, or a substring of the device name/description) and writes them to
    /// <paramref name="outputPcapPath"/>. Both bounds are clamped. Cancelling
    /// <paramref name="ct"/> stops the capture early and keeps the packets
    /// written so far — cancellation is a normal end, not an error.
    /// </summary>
    public async Task<CaptureResult> CaptureAsync(
        string interfaceIpOrName, int maxSeconds, int maxPackets, string outputPcapPath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPcapPath);
        var seconds = ClampSeconds(maxSeconds);
        var packets = ClampPackets(maxPackets);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);

        // Backend 1: SharpPcap (needs Npcap/libpcap at runtime).
        var sharp = await TrySharpPcapAsync(interfaceIpOrName, packets, outputPcapPath, deadline, ct)
            .ConfigureAwait(false);
        if (sharp.Result is not null) return sharp.Result;

        // Backend 2: Windows raw socket (no driver needed, needs admin + an IP).
        var raw = await TryRawSocketAsync(interfaceIpOrName, packets, outputPcapPath, deadline, ct)
            .ConfigureAwait(false);
        if (raw.Result is not null)
        {
            // Captured, but tell the caller the primary backend was unavailable.
            return raw.Result with
            {
                Error = raw.Result.Error ?? $"SharpPcap unavailable ({sharp.Error}); used the raw-socket fallback.",
            };
        }

        var reason = $"Packet capture failed. SharpPcap: {sharp.Error ?? "not attempted"}. " +
                     $"Raw socket: {raw.Error ?? "not attempted"}.";
        return new CaptureResult(0, FileSizeOrZero(outputPcapPath), outputPcapPath, reason, BackendNone);
    }

    // ---------------------------------------------------------------- SharpPcap

    /// <summary>One backend's outcome: a result on success, otherwise the failure reason.</summary>
    private sealed record Attempt(CaptureResult? Result, string? Error);

    private static async Task<Attempt> TrySharpPcapAsync(
        string interfaceIpOrName, int maxPackets, string outputPath,
        DateTimeOffset deadline, CancellationToken ct)
    {
        ILiveDevice? device = null;
        try
        {
            device = SelectPcapDevice(interfaceIpOrName, out var selectError);
            if (device is null) return new Attempt(null, selectError);

            var result = await Task.Run(
                () => CaptureWithPcap(device, maxPackets, outputPath, deadline, ct), ct)
                .ConfigureAwait(false);
            return new Attempt(result, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Caller cancelled before/during device setup: report what exists.
            return new Attempt(new CaptureResult(0, FileSizeOrZero(outputPath), outputPath, null, BackendSharpPcap), null);
        }
        catch (Exception ex)
        {
            return new Attempt(null, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try { device?.Close(); } catch { /* best-effort cleanup */ }
        }
    }

    private static CaptureResult CaptureWithPcap(
        ILiveDevice device, int maxPackets, string outputPath, DateTimeOffset deadline, CancellationToken ct)
    {
        device.Open(new DeviceConfiguration
        {
            Mode = DeviceModes.Promiscuous,
            ReadTimeout = 500,
        });

        using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        PcapWriter? writer = null;
        try
        {
            while (writer is null || writer.PacketsWritten < maxPackets)
            {
                if (DateTimeOffset.UtcNow >= deadline || ct.IsCancellationRequested) break;
                var status = device.GetNextPacket(out var capture);
                if (status != GetPacketStatus.PacketRead) continue; // timeout — re-check bounds
                var raw = capture.GetPacket();
                if (raw is null || raw.Data is null || raw.Data.Length == 0) continue;

                // The link type is only known once the first packet arrives;
                // create the writer lazily so the header declares it correctly.
                writer ??= new PcapWriter(stream, ToPcapLinkType(raw.LinkLayerType), leaveOpen: true);
                var timestamp = DateTimeOffset.FromUnixTimeSeconds((long)raw.Timeval.Seconds)
                    .AddMicroseconds((long)raw.Timeval.MicroSeconds);
                writer.WritePacket(raw.Data, timestamp);
            }
        }
        finally
        {
            // No packets at all: still leave a valid, empty PCAP file behind.
            writer ??= new PcapWriter(stream, ToPcapLinkType(device.LinkType), leaveOpen: true);
            writer.Dispose();
        }

        var done = writer!;
        return new CaptureResult(done.PacketsWritten, done.BytesWritten, outputPath, null, BackendSharpPcap);
    }

    private static ILiveDevice? SelectPcapDevice(string interfaceIpOrName, out string error)
    {
        IReadOnlyList<ILiveDevice> devices;
        try
        {
            devices = CaptureDeviceList.Instance;
        }
        catch (Exception ex)
        {
            error = $"no pcap driver available ({ex.GetType().Name}: {ex.Message}); " +
                    "install Npcap on Windows or libpcap on Linux/macOS";
            return null;
        }

        if (devices is null || devices.Count == 0)
        {
            error = "no capture devices found — the Npcap/libpcap driver may not be installed or running";
            return null;
        }

        var wanted = interfaceIpOrName?.Trim() ?? string.Empty;
        if (wanted.Length == 0)
        {
            error = string.Empty;
            return devices[0];
        }

        var isIp = IPAddress.TryParse(wanted, out var wantedIp);
        foreach (var candidate in devices)
        {
            if (string.Equals(candidate.Name, wanted, StringComparison.OrdinalIgnoreCase)) { error = string.Empty; return candidate; }
            // Address lists live on the concrete libpcap device type, not ILiveDevice.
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

    private static uint ToPcapLinkType(LinkLayers link) => link switch
    {
        LinkLayers.Ethernet => PcapWriter.LinkTypeEthernet,
        LinkLayers.Raw => PcapWriter.LinkTypeRaw,
        _ => (uint)link,
    };

    // -------------------------------------------------------------- Raw socket

    private static async Task<Attempt> TryRawSocketAsync(
        string interfaceIpOrName, int maxPackets, string outputPath,
        DateTimeOffset deadline, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new Attempt(null,
                "the raw-socket fallback requires Windows (SIO_RCVALL); " +
                $"this host runs {RuntimeInformation.OSDescription}");
        }
        if (!IPAddress.TryParse(interfaceIpOrName?.Trim(), out var bindAddress))
        {
            return new Attempt(null,
                "the raw-socket fallback needs a local interface IP address, " +
                $"but '{interfaceIpOrName}' is not an IP address");
        }

        try
        {
            var result = await CaptureWithRawSocketAsync(bindAddress, maxPackets, outputPath, deadline, ct)
                .ConfigureAwait(false);
            return new Attempt(result, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new Attempt(new CaptureResult(0, FileSizeOrZero(outputPath), outputPath, null, BackendRawSocket), null);
        }
        catch (Exception ex)
        {
            return new Attempt(null, $"{ex.GetType().Name}: {ex.Message} (raw sockets usually require an elevated/admin process)");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<CaptureResult> CaptureWithRawSocketAsync(
        IPAddress bindAddress, int maxPackets, string outputPath,
        DateTimeOffset deadline, CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
        socket.Bind(new IPEndPoint(bindAddress, 0));
        // SIO_RCVALL (ReceiveAll): deliver every IPv4 packet seen by this interface.
        socket.IOControl(IOControlCode.ReceiveAll, BitConverter.GetBytes(1), null);
        socket.ReceiveTimeout = 500;

        await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new PcapWriter(stream, PcapWriter.LinkTypeRaw, leaveOpen: true);
        var buffer = new byte[65535];

        while (writer.PacketsWritten < maxPackets)
        {
            if (DateTimeOffset.UtcNow >= deadline || ct.IsCancellationRequested) break;
            int received;
            try
            {
                received = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, ct)
                    .ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
            {
                continue; // idle poll — re-check deadline/cancellation
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            if (received <= 0) continue;
            writer.WritePacket(buffer.AsSpan(0, received), DateTimeOffset.UtcNow);
        }

        writer.Flush();
        return new CaptureResult(writer.PacketsWritten, writer.BytesWritten, outputPath, null, BackendRawSocket);
    }

    private static long FileSizeOrZero(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }
}
