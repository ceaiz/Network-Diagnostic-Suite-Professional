using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Statistics;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

public sealed class PingService : IPingService
{
    public async Task<PingResult> PingAsync(string target, int count, int timeoutMs, int intervalMs, CancellationToken ct = default)
    {
        count = Math.Clamp(count, 1, 1000);
        timeoutMs = Math.Clamp(timeoutMs, 100, 120000);
        intervalMs = Math.Clamp(intervalMs, 10, 10000);
        var packets = new List<PingPacket>(count);
        for (var i = 1; i <= count; i++)
        {
            ct.ThrowIfCancellationRequested();
            packets.Add(await SendSingleAsync(target, i, timeoutMs, ct));
            if (i < count) await Task.Delay(intervalMs, ct);
        }
        return BuildResult(target, packets);
    }

    public async Task<PingResult> PingOnceAsync(string target, int timeoutMs, CancellationToken ct = default)
    {
        var packet = await SendSingleAsync(target, 1, Math.Clamp(timeoutMs, 100, 120000), ct);
        return BuildResult(target, [packet]);
    }

    public async IAsyncEnumerable<PingResult> PingContinuousAsync(
        string target, int timeoutMs, int intervalMs,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        timeoutMs = Math.Clamp(timeoutMs, 100, 120000);
        intervalMs = Math.Clamp(intervalMs, 10, 60000);
        var sequence = 0;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            sequence++;
            var packet = await SendSingleAsync(target, sequence, timeoutMs, ct);
            yield return BuildResult(target, [packet]);
            var elapsed = DateTimeOffset.UtcNow - started;
            var remaining = TimeSpan.FromMilliseconds(intervalMs) - elapsed;
            if (remaining > TimeSpan.Zero)
            {
                try { await Task.Delay(remaining, ct); }
                catch (OperationCanceledException) { yield break; }
            }
        }
    }

    public async Task<bool> IsReachableAsync(string target, int timeoutMs, CancellationToken ct = default)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(target, Math.Clamp(timeoutMs, 100, 10000), new byte[32]).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs + 250), ct);
            return reply.Status == IPStatus.Success;
        }
        catch (Exception ex) when (ex is PingException or TimeoutException or OperationCanceledException or SocketException)
        {
            return false;
        }
    }

    private static async Task<PingPacket> SendSingleAsync(string target, int sequence, int timeoutMs, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(target, timeoutMs, new byte[32], new PingOptions(64, true))
                .WaitAsync(TimeSpan.FromMilliseconds(timeoutMs + 250), ct);
            var success = reply.Status == IPStatus.Success;
            return new PingPacket(sequence, success, success ? reply.RoundtripTime : null,
                reply.Address?.ToString(), reply.Status.ToString(), started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new PingPacket(sequence, false, null, null, "TimedOut", started);
        }
        catch (TimeoutException)
        {
            return new PingPacket(sequence, false, null, null, "TimedOut", started);
        }
        catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException)
        {
            return new PingPacket(sequence, false, null, null, $"{ex.GetType().Name}: {ex.Message}", started);
        }
    }

    public static PingResult BuildResult(string target, IReadOnlyList<PingPacket> packets)
    {
        var rtts = packets.Where(p => p.Success && p.RoundTripMs.HasValue).Select(p => p.RoundTripMs!.Value).ToList();
        var received = rtts.Count;
        var stats = new PingStatistics(
            target, packets.Count, received, Statistics.LossPercent(packets.Count, received),
            Statistics.Min(rtts), Statistics.Max(rtts), Statistics.Average(rtts), Statistics.Median(rtts),
            Statistics.Jitter(rtts), Statistics.StandardDeviation(rtts), DetectFamily(target));
        return new PingResult(target, packets, stats, DateTimeOffset.UtcNow);
    }

    public static EndpointFamily DetectFamily(string target) =>
        IPAddress.TryParse(target, out var ip)
            ? ip.AddressFamily == AddressFamily.InterNetworkV6 ? EndpointFamily.IPv6 : EndpointFamily.IPv4
            : EndpointFamily.Unknown;
}
