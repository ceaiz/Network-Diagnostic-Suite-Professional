using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>HTTP/HTTPS probe with separate DNS/TCP/TLS phase timings. Certificate validation is never bypassed.</summary>
public sealed class HttpProbeService : IHttpProbeService
{
    // One shared handler/client for the whole process: connection pooling, DNS re-resolve
    // every 5 minutes, no socket churn per probe. Per-call timeouts are enforced via CTS.
    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = SslProtocols.None }
    };

    private static readonly HttpClient SharedClient = new(SharedHandler, disposeHandler: false)
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public async Task<HttpProbeResultModel> ProbeAsync(string target, int timeoutMs, CancellationToken ct = default)
    {
        var url = NormalizeUrl(target);
        var uri = new Uri(url);
        var started = DateTimeOffset.UtcNow;
        var all = Stopwatch.StartNew();
        double dnsMs = 0, tcpMs = 0, tlsMs = 0, ttfbMs = 0;
        int? status = null;
        string? reason = null, tlsVersion = null, certSubject = null, certIssuer = null;
        DateTimeOffset? certExpires = null;
        long bytes = 0;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var watch = Stopwatch.StartNew();
            IPAddress[] addresses;
            if (IPAddress.TryParse(uri.Host, out var literal)) addresses = [literal];
            else addresses = await Dns.GetHostAddressesAsync(uri.Host).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
            dnsMs = watch.Elapsed.TotalMilliseconds;
            var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault()
                ?? throw new SocketException((int)SocketError.HostNotFound);

            watch.Restart();
            using (var client = new TcpClient(address.AddressFamily))
            {
                await client.ConnectAsync(address, uri.Port, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
                tcpMs = watch.Elapsed.TotalMilliseconds;
                if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                {
                    watch.Restart();
                    using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = uri.Host,
                        EnabledSslProtocols = SslProtocols.None // platform default, never weakened
                    }, ct).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
                    tlsMs = watch.Elapsed.TotalMilliseconds;
                    tlsVersion = ssl.SslProtocol.ToString();
                    if (ssl.RemoteCertificate is not null)
                    {
                        using var cert = new X509Certificate2(ssl.RemoteCertificate);
                        certSubject = cert.Subject;
                        certIssuer = cert.Issuer;
                        certExpires = new DateTimeOffset(cert.NotAfter.ToUniversalTime());
                    }
                }
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd($"NetworkDiagnosticSuiteProfessional/{typeof(HttpProbeService).Assembly.GetName().Version?.ToString(3) ?? "1.2"} (local diagnostic tool)");
            watch.Restart();
            using var requestCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct);
            requestCts.CancelAfter(Math.Max(timeoutMs, 1000));
            using var response = await SharedClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestCts.Token);
            ttfbMs = watch.Elapsed.TotalMilliseconds;
            status = (int)response.StatusCode;
            reason = response.ReasonPhrase;
            foreach (var h in response.Headers) headers[h.Key] = string.Join(", ", h.Value);
            foreach (var h in response.Content.Headers) headers[h.Key] = string.Join(", ", h.Value);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[81920];
            while (bytes < 10 * 1024 * 1024)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, 10 * 1024 * 1024 - bytes)), ct);
                if (n == 0) break;
                bytes += n;
            }
            var success = response.IsSuccessStatusCode;
            return new HttpProbeResultModel(url, success, dnsMs, tcpMs, tlsMs, ttfbMs, all.Elapsed.TotalMilliseconds,
                status, reason, bytes, tlsVersion, certSubject, certIssuer, certExpires, headers,
                success ? null : $"HTTP status {(int)response.StatusCode} {response.ReasonPhrase}", started);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or AuthenticationException or IOException
            or TaskCanceledException or UriFormatException or InvalidOperationException or TimeoutException)
        {
            return new HttpProbeResultModel(url, false, dnsMs, tcpMs, tlsMs, ttfbMs, all.Elapsed.TotalMilliseconds,
                status, reason, bytes, tlsVersion, certSubject, certIssuer, certExpires, headers, ex.Message, started);
        }
    }

    public async Task<TlsCertificateInfo> CheckCertificateAsync(string host, int port, int timeoutMs, CancellationToken ct = default)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
            using var tcp = new TcpClient(addresses[0].AddressFamily);
            await tcp.ConnectAsync(addresses[0], port, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
            using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.None
            }, ct).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
            using var cert = ssl.RemoteCertificate is null ? null : new X509Certificate2(ssl.RemoteCertificate);
            var chain = new List<string>();
            if (cert is not null)
            {
                using var chainBuilder = new X509Chain();
                _ = chainBuilder.Build(cert); // informational listing; platform validation already enforced by SslStream
                chain.AddRange(chainBuilder.ChainElements.Select(e => e.Certificate.Subject));
            }
            var expires = cert is null ? (DateTimeOffset?)null : new DateTimeOffset(cert.NotAfter.ToUniversalTime());
            return new TlsCertificateInfo(host, cert is not null && expires > DateTimeOffset.UtcNow,
                cert?.Subject, cert?.Issuer,
                cert is null ? (DateTimeOffset?)null : new DateTimeOffset(cert.NotBefore.ToUniversalTime()), expires,
                expires.HasValue ? (int)Math.Floor((expires.Value - DateTimeOffset.UtcNow).TotalDays) : null,
                ssl.SslProtocol.ToString(), chain,
                cert is null ? "The server did not present a certificate."
                    : expires <= DateTimeOffset.UtcNow ? "The certificate is expired." : null);
        }
        catch (Exception ex) when (ex is SocketException or AuthenticationException or IOException
            or TaskCanceledException or ArgumentException or TimeoutException or InvalidOperationException)
        {
            return new TlsCertificateInfo(host, false, null, null, null, null, null, null, [], ex.Message);
        }
    }

    public static string NormalizeUrl(string input)
    {
        var value = input.Contains("://", StringComparison.Ordinal) ? input : "https://" + input;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new UriFormatException("Target must be a valid HTTP or HTTPS URL or host name.");
        return uri.ToString();
    }
}

/// <summary>Bandwidth test against Cloudflare's public speed endpoints with explicit transfer caps.</summary>
public sealed class BandwidthTestService : IBandwidthTestService
{
    private const string Endpoint = "https://speed.cloudflare.com";

    // Static client: reused across runs so TLS sessions and DNS stay warm.
    private static readonly HttpClient SpeedClient = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(120)
    };

    public async Task<BandwidthResultModel> RunAsync(int megabytesPerDirection, CancellationToken ct = default)
    {
        megabytesPerDirection = Math.Clamp(megabytesPerDirection, 1, 100);
        var totalBytes = (long)megabytesPerDirection * 1024 * 1024;
        var started = DateTimeOffset.UtcNow;
        double? downMbps = null, upMbps = null, stability = null;
        double downSec = 0, upSec = 0;
        long downBytes = 0, upBytes = 0;
        var segmentSpeeds = new List<double>();
        try
        {
            var client = SpeedClient;

            var watch = Stopwatch.StartNew();
            using (var response = await client.GetAsync($"{Endpoint}/__down?bytes={totalBytes}", HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[81920];
                const long segmentBytes = 1024 * 1024;
                var segmentStart = 0L;
                var segmentWatch = Stopwatch.StartNew();
                while (downBytes < totalBytes)
                {
                    var n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, totalBytes - downBytes)), ct);
                    if (n == 0) break;
                    downBytes += n;
                    if (downBytes - segmentStart >= segmentBytes)
                    {
                        segmentSpeeds.Add((downBytes - segmentStart) * 8d / Math.Max(segmentWatch.Elapsed.TotalSeconds, 0.001) / 1_000_000d);
                        segmentStart = downBytes;
                        segmentWatch.Restart();
                    }
                }
                if (downBytes > segmentStart)
                    segmentSpeeds.Add((downBytes - segmentStart) * 8d / Math.Max(segmentWatch.Elapsed.TotalSeconds, 0.001) / 1_000_000d);
            }
            downSec = Math.Max(watch.Elapsed.TotalSeconds, 0.001);
            downMbps = downBytes * 8d / downSec / 1_000_000d;
            if (segmentSpeeds.Count >= 2)
            {
                var avg = segmentSpeeds.Average();
                if (avg > 0)
                {
                    var sd = Math.Sqrt(segmentSpeeds.Average(v => (v - avg) * (v - avg)));
                    stability = Math.Clamp(100 - sd / avg * 100, 0, 100);
                }
            }

            var payload = new byte[totalBytes];
            Random.Shared.NextBytes(payload);
            watch.Restart();
            using (var content = new ByteArrayContent(payload))
            using (var response = await client.PostAsync($"{Endpoint}/__up", content, ct))
            {
                response.EnsureSuccessStatusCode();
            }
            upSec = Math.Max(watch.Elapsed.TotalSeconds, 0.001);
            upMbps = totalBytes * 8d / upSec / 1_000_000d;
            upBytes = totalBytes;
            return new BandwidthResultModel(downMbps, upMbps, downSec, upSec, downBytes, upBytes, stability, Endpoint, null, started);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            return new BandwidthResultModel(downMbps, upMbps, downSec, upSec, downBytes, upBytes, stability, Endpoint, ex.Message, started);
        }
    }
}
