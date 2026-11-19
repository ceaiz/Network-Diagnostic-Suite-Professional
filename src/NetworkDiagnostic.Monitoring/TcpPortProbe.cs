using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace NetworkDiagnostic.Monitoring;

/// <summary>
/// TCP connect probe for TcpPort multi-target entries (v2.1.0). A completed
/// connect within the timeout means the service is accepting connections;
/// refusal, timeout and DNS/socket failures are reported as a Down outcome
/// with the reason in the error text. Never throws (except caller
/// cancellation): probe faults are data, matching
/// <see cref="MultiTargetMonitor"/>'s fault-isolation discipline.
/// Implemented directly on <see cref="Socket"/> (not TcpClient) so the
/// connect semantics are exactly the OS's.
/// </summary>
public static class TcpPortProbe
{
    public static async Task<TargetProbeOutcome> ProbeAsync(
        string host, int port, int timeoutMs, DateTimeOffset started, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            if (addresses.Length == 0)
                return new TargetProbeOutcome(false, null, started, $"TCP probe could not resolve '{host}'.");
            // Prefer IPv4 like the rest of the app's probes; fall back to the first address.
            var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Math.Clamp(timeoutMs, 100, 60_000));
            await socket.ConnectAsync(new IPEndPoint(address, port), timeout.Token).ConfigureAwait(false);
            watch.Stop();
            return new TargetProbeOutcome(true, watch.Elapsed.TotalMilliseconds, started);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            return new TargetProbeOutcome(false, null, started,
                $"TCP connect to {host}:{port} timed out after {timeoutMs} ms.");
        }
        catch (SocketException ex)
        {
            return new TargetProbeOutcome(false, null, started,
                $"TCP connect to {host}:{port} failed: {ex.SocketErrorCode}.");
        }
        catch (Exception ex)
        {
            return new TargetProbeOutcome(false, null, started,
                $"TCP connect to {host}:{port} failed: {ex.Message}");
        }
    }
}
