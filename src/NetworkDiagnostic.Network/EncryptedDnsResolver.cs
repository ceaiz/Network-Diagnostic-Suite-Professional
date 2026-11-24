using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>Encrypted DNS (v2.2.0): DNS-over-HTTPS (RFC 8484, wire-format POST)
/// and DNS-over-TLS (RFC 7858, TCP/853 with length-prefixed wire messages).
/// Both reuse <see cref="DnsService"/>'s internal wire codec (same assembly)
/// and return the existing <see cref="DnsAnswer"/> shape the benchmark consumes.</summary>
public sealed class EncryptedDnsResolver : IDisposable
{
    private static readonly Dictionary<string, ushort> TypeCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = 1, ["NS"] = 2, ["CNAME"] = 5, ["PTR"] = 12, ["MX"] = 15, ["TXT"] = 16, ["AAAA"] = 28
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string, int, CancellationToken, Task<Stream>>? _dotStreamFactory;

    /// <param name="http">Injectable for tests.</param>
    /// <param name="dotStreamFactory">Seam for tests: given (host, port, ct) returns a
    /// connected, TLS-authenticated duplex stream. Null = real TcpClient+SslStream.</param>
    public EncryptedDnsResolver(HttpClient? http = null, Func<string, int, CancellationToken, Task<Stream>>? dotStreamFactory = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _dotStreamFactory = dotStreamFactory;
    }

    private bool _disposed;

    /// <summary>Disposes the internally created <see cref="HttpClient"/> when
    /// this resolver created it (v2.5 audit fix: the ownership flag existed
    /// but nothing ever disposed the client). An injected client stays the
    /// caller's responsibility.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp) _http.Dispose();
        GC.SuppressFinalize(this);
    }

    public async Task<DnsAnswer> QueryDohAsync(KnownDnsResolver resolver, string name, string recordType = "A", int timeoutMs = 2500, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        if (string.IsNullOrWhiteSpace(resolver.DohEndpoint))
            return new DnsAnswer(name, recordType, $"{resolver.Name} (DoH)", false, 0, [], $"{resolver.Name} does not publish a DoH endpoint.", DateTimeOffset.UtcNow);
        return await QueryDohAsync(resolver.DohEndpoint, name, recordType, timeoutMs, ct);
    }

    public async Task<DnsAnswer> QueryDohAsync(string dohEndpoint, string name, string recordType = "A", int timeoutMs = 2500, CancellationToken ct = default)
    {
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var display = $"{dohEndpoint} (DoH)";
        try
        {
            if (!TypeCodes.TryGetValue(recordType, out var typeCode)) throw new ArgumentException($"Unsupported record type '{recordType}'.");
            var request = DnsService.BuildRequest(name, typeCode);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, dohEndpoint);
            httpRequest.Content = new ByteArrayContent(request);
            httpRequest.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");
            httpRequest.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/dns-message"));
            using var response = await _http.SendAsync(httpRequest, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
                return new DnsAnswer(name, recordType, display, false, watch.Elapsed.TotalMilliseconds, [], $"DoH server returned HTTP {(int)response.StatusCode}.", started);
            var data = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token);
            var (answers, error) = DnsService.ParseResponse(request.AsSpan(0, 2).ToArray(), data);
            return new DnsAnswer(name, recordType, display, error is null && answers.Count > 0, watch.Elapsed.TotalMilliseconds,
                answers, error ?? (answers.Count == 0 ? "No answer records returned." : null), started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new DnsAnswer(name, recordType, display, false, watch.Elapsed.TotalMilliseconds, [], $"DoH timeout after {timeoutMs} ms.", started);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or ArgumentException or IOException or InvalidOperationException)
        {
            return new DnsAnswer(name, recordType, display, false, watch.Elapsed.TotalMilliseconds, [], ex.Message, started);
        }
    }

    public async Task<DnsAnswer> QueryDotAsync(KnownDnsResolver resolver, string name, string recordType = "A", int timeoutMs = 2500, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        if (string.IsNullOrWhiteSpace(resolver.DotHostname))
            return new DnsAnswer(name, recordType, $"{resolver.Name} (DoT)", false, 0, [], $"{resolver.Name} does not publish a DoT hostname.", DateTimeOffset.UtcNow);
        return await QueryDotAsync(resolver.DotHostname, name, recordType, timeoutMs, ct);
    }

    public async Task<DnsAnswer> QueryDotAsync(string dotHostname, string name, string recordType = "A", int timeoutMs = 2500, CancellationToken ct = default)
    {
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var display = $"{dotHostname} (DoT)";
        try
        {
            if (!TypeCodes.TryGetValue(recordType, out var typeCode)) throw new ArgumentException($"Unsupported record type '{recordType}'.");
            var request = DnsService.BuildRequest(name, typeCode);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            await using var stream = await OpenDotStreamAsync(dotHostname, 853, timeoutCts.Token);
            await stream.WriteAsync(FrameMessage(request), timeoutCts.Token);
            await stream.FlushAsync(timeoutCts.Token);
            var data = await ReadFramedMessageAsync(stream, timeoutCts.Token);
            var (answers, error) = DnsService.ParseResponse(request.AsSpan(0, 2).ToArray(), data);
            return new DnsAnswer(name, recordType, display, error is null && answers.Count > 0, watch.Elapsed.TotalMilliseconds,
                answers, error ?? (answers.Count == 0 ? "No answer records returned." : null), started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new DnsAnswer(name, recordType, display, false, watch.Elapsed.TotalMilliseconds, [], $"DoT timeout after {timeoutMs} ms.", started);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or IOException or InvalidOperationException or System.Security.Authentication.AuthenticationException)
        {
            return new DnsAnswer(name, recordType, display, false, watch.Elapsed.TotalMilliseconds, [], ex.Message, started);
        }
    }

    private async Task<Stream> OpenDotStreamAsync(string host, int port, CancellationToken ct)
    {
        if (_dotStreamFactory is not null) return await _dotStreamFactory(host, port, ct);
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, ct);
            var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct);
            return ssl;
        }
        catch { tcp.Dispose(); throw; }
    }

    internal static byte[] FrameMessage(byte[] message)
    {
        var framed = new byte[message.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)message.Length);
        message.CopyTo(framed, 2);
        return framed;
    }

    internal static async Task<byte[]> ReadFramedMessageAsync(Stream stream, CancellationToken ct = default)
    {
        var prefix = new byte[2];
        await ReadExactlyAsync(stream, prefix, ct);
        var length = BinaryPrimitives.ReadUInt16BigEndian(prefix);
        var data = new byte[length];
        await ReadExactlyAsync(stream, data, ct);
        return data;
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) throw new IOException("DoT stream closed before a complete message was received.");
            read += n;
        }
    }
}
