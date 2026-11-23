using System.Net;
using System.Net.Http.Headers;
using NetworkDiagnostic.Core.Validation;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

// ── v2.3.0 (session_19): lightweight HTTP probe + gateway-target classifier ──

/// <summary>Stub handler: records every request, replies via a script, and
/// serves bodies through a stream that counts how much was actually read —
/// so a test can prove the probe never consumes a full body.</summary>
internal sealed class V23StubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _responder;
    public V23StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) => _responder = responder;
    public List<(HttpMethod Method, string? Range)> Requests { get; } = [];
    public TrackingStream? LastBody { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request.Method, request.Headers.Range?.ToString()));
        var response = _responder(request, Requests.Count);
        if (response.Content is not null)
        {
            // Wrap whatever content the script supplied so reads are observable.
            var inner = response.Content;
            var task = inner.ReadAsStreamAsync(cancellationToken);
            var stream = task.IsCompletedSuccessfully ? task.Result : inner.ReadAsStreamAsync(cancellationToken).Result;
            LastBody = new TrackingStream(stream);
            var wrapped = new StreamContent(LastBody);
            foreach (var h in inner.Headers) wrapped.Headers.TryAddWithoutValidation(h.Key, h.Value);
            response.Content = wrapped;
        }
        return Task.FromResult(response);
    }

    internal sealed class TrackingStream(Stream inner) : Stream
    {
        public long BytesRead;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count); BytesRead += n; return n;
        }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            var n = await inner.ReadAsync(buffer.AsMemory(offset, count), ct); BytesRead += n; return n;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = await inner.ReadAsync(buffer, ct); BytesRead += n; return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class V23HttpProbeTests
{
    private static readonly Uri Target = new("https://www.cloudflare.com/");

    private static HttpResponseMessage Respond(HttpStatusCode status, string body = "")
    {
        var response = new HttpResponseMessage(status);
        if (body.Length > 0) response.Content = new StringContent(body);
        return response;
    }

    [Fact]
    public async Task Lightweight_probe_sends_HEAD_and_never_reads_the_body()
    {
        var handler = new V23StubHandler((_, _) => Respond(HttpStatusCode.OK, new string('x', 100_000)));
        using var http = new HttpClient(handler);
        using var response = await HttpProbeService.SendLightweightProbeAsync(http, Target);

        Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Head, handler.Requests[0].Method);
        Assert.Equal(200, (int)response.StatusCode);
        Assert.True(HttpProbeService.IsProbeSuccess((int)response.StatusCode));
        // ResponseHeadersRead + no body read: the tracking stream saw nothing.
        Assert.NotNull(handler.LastBody);
        Assert.Equal(0, handler.LastBody!.BytesRead);
    }

    [Fact]
    public async Task Lightweight_probe_falls_back_to_ranged_GET_on_405_without_consuming_body()
    {
        var handler = new V23StubHandler((req, _) => req.Method == HttpMethod.Head
            ? Respond(HttpStatusCode.MethodNotAllowed)
            : Respond(HttpStatusCode.PartialContent, new string('y', 100_000)));
        using var http = new HttpClient(handler);
        using var response = await HttpProbeService.SendLightweightProbeAsync(http, Target);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Head, handler.Requests[0].Method);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("bytes=0-0", handler.Requests[1].Range);
        Assert.Equal(206, (int)response.StatusCode);
        Assert.True(HttpProbeService.IsProbeSuccess((int)response.StatusCode));
        Assert.NotNull(handler.LastBody);
        Assert.Equal(0, handler.LastBody!.BytesRead);
    }

    [Fact]
    public async Task Lightweight_probe_falls_back_on_501_too()
    {
        var handler = new V23StubHandler((req, _) => req.Method == HttpMethod.Head
            ? Respond(HttpStatusCode.NotImplemented)
            : Respond(HttpStatusCode.OK));
        using var http = new HttpClient(handler);
        using var response = await HttpProbeService.SendLightweightProbeAsync(http, Target);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("bytes=0-0", handler.Requests[1].Range);
        Assert.True(HttpProbeService.IsProbeSuccess((int)response.StatusCode));
    }

    [Fact]
    public async Task Lightweight_probe_does_not_fall_back_on_other_statuses()
    {
        var handler = new V23StubHandler((_, _) => Respond(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        using var response = await HttpProbeService.SendLightweightProbeAsync(http, Target);

        Assert.Single(handler.Requests);
        Assert.Equal(404, (int)response.StatusCode);
        Assert.False(HttpProbeService.IsProbeSuccess((int)response.StatusCode));
    }

    [Fact]
    public void Probe_success_semantics_cover_2xx_and_3xx_only()
    {
        Assert.True(HttpProbeService.IsProbeSuccess(200));
        Assert.True(HttpProbeService.IsProbeSuccess(204));
        Assert.True(HttpProbeService.IsProbeSuccess(301));
        Assert.True(HttpProbeService.IsProbeSuccess(304));
        Assert.False(HttpProbeService.IsProbeSuccess(199));
        Assert.False(HttpProbeService.IsProbeSuccess(404));
        Assert.False(HttpProbeService.IsProbeSuccess(500));
    }
}

public sealed class V23GatewayClassifierTests
{
    [Fact]
    public void Same_target_is_detected_case_and_format_insensitively()
    {
        var result = GatewayTargetClassifier.Classify("YouTube.com", "youtube.com");
        Assert.True(result.IsSameAsInternet);
        Assert.True(result.HasIssue);

        var urlForm = GatewayTargetClassifier.Classify("https://youtube.com/", "YOUTUBE.COM.");
        Assert.True(urlForm.IsSameAsInternet);
    }

    [Fact]
    public void Public_hostname_is_flagged()
    {
        var result = GatewayTargetClassifier.Classify("youtube.com", "1.1.1.1");
        Assert.True(result.Issues.HasFlag(GatewayTargetIssues.PublicHostname));
        Assert.True(result.IsPublic);
        Assert.False(result.IsSameAsInternet);
        Assert.NotNull(GatewayTargetClassifier.BuildWarning(result));
    }

    [Fact]
    public void Public_IP_is_flagged()
    {
        foreach (var ip in new[] { "8.8.8.8", "1.1.1.1", "93.184.216.34", "172.32.0.1", "11.0.0.1" })
        {
            var result = GatewayTargetClassifier.Classify(ip, "cloudflare.com");
            Assert.True(result.Issues.HasFlag(GatewayTargetIssues.PublicAddress), ip);
        }
    }

    [Fact]
    public void Private_and_loopback_addresses_are_not_flagged()
    {
        foreach (var ip in new[]
        {
            "192.168.1.1", "192.168.0.254", "10.0.0.1", "10.255.255.254",
            "172.16.0.1", "172.31.255.254", "127.0.0.1", "169.254.1.1",
            "::1", "fe80::1", "fd00::1"
        })
        {
            var result = GatewayTargetClassifier.Classify(ip, "1.1.1.1");
            Assert.Equal(GatewayTargetIssues.None, result.Issues);
            Assert.Null(GatewayTargetClassifier.BuildWarning(result));
        }
    }

    [Fact]
    public void Blank_gateway_means_auto_and_is_never_flagged()
    {
        Assert.Equal(GatewayTargetIssues.None, GatewayTargetClassifier.Classify(null, "1.1.1.1").Issues);
        Assert.Equal(GatewayTargetIssues.None, GatewayTargetClassifier.Classify("  ", "1.1.1.1").Issues);
    }

    [Fact]
    public void Session19_shape_is_flagged_on_every_axis()
    {
        // session_19: gateway = youtube.com, gateway ≈ internet ≈ 210 ms.
        var result = GatewayTargetClassifier.Classify("youtube.com", "1.1.1.1");
        Assert.True(result.IsPublic);
        Assert.True(GatewayTargetClassifier.HasImplausibleLatency(
            new double?[] { 198, 232, 200, 218, 207 }));
        Assert.True(GatewayTargetClassifier.LooksLikeSamePath(
            new double?[] { 198, 232, 200, 218, 207 },
            new double?[] { 210, 233, 201, 210, 207 }));
    }

    [Fact]
    public void Latency_plausibility_flags_median_210_and_passes_median_3()
    {
        Assert.True(GatewayTargetClassifier.HasImplausibleLatency(new double?[] { 205, 210, 215, 208 }));
        Assert.False(GatewayTargetClassifier.HasImplausibleLatency(new double?[] { 2, 3, 3, 4, 3 }));
        // A single spike must not flag: the median stays low.
        Assert.False(GatewayTargetClassifier.HasImplausibleLatency(new double?[] { 3, 3, 900, 2, 4 }));
        Assert.Equal(50.0, GatewayTargetClassifier.LanPlausibilityThresholdMs);
    }

    [Fact]
    public void Same_path_hint_needs_several_rounds_and_a_slow_gateway()
    {
        // Too few rounds.
        Assert.False(GatewayTargetClassifier.LooksLikeSamePath(
            new double?[] { 210, 212 }, new double?[] { 209, 211 }));
        // Plenty of rounds but a healthy LAN gateway that merely resembles
        // nothing — fast gateway never looks like the same path.
        Assert.False(GatewayTargetClassifier.LooksLikeSamePath(
            new double?[] { 2, 3, 2, 3 }, new double?[] { 210, 211, 209, 210 }));
        // Slow gateway, unrelated (much slower) internet: not the same path.
        Assert.False(GatewayTargetClassifier.LooksLikeSamePath(
            new double?[] { 210, 212, 208, 211 }, new double?[] { 900, 880, 920, 910 }));
    }
}
