using System.Net;
using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Analytics;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

// ── Shared fakes ────────────────────────────────────────────────────────────
internal sealed class V22FakeSettings : ISettingsService
{
    public V22FakeSettings(AppSettings settings) => Current = settings;
    public AppSettings Current { get; set; }
    public string SettingsFilePath => string.Empty;
    public event EventHandler<AppSettings>? SettingsChanged;
    public AppSettings Load() => Current;
    public (bool Valid, string Error) Save(AppSettings s) { Current = s; SettingsChanged?.Invoke(this, s); return (true, ""); }
    public AppSettings Reset() => Current = new AppSettings();
}

internal sealed class V22FakeRecorder : IEventRecorder
{
    public List<NetworkEvent> Events { get; } = [];
    public event EventHandler<NetworkEvent>? EventRecorded;
    public Task RecordAsync(NetworkEvent e) { Events.Add(e); EventRecorded?.Invoke(this, e); return Task.CompletedTask; }
}

internal sealed class V22FakeNotifications : INotificationService
{
    public List<NetworkEvent> Notified { get; } = [];
    public NotificationAttempt? LastAttempt => null;
    public event EventHandler<NotificationAttempt>? AttemptCompleted { add { } remove { } }
    public Task<NotificationResult> SendAsync(NetworkEvent alert, CancellationToken ct = default) { Notified.Add(alert); return Task.FromResult(new NotificationResult(true, ["Fake"], [])); }
    public Task<NotificationResult> SendTestAsync(NotificationSettings? o = null, CancellationToken ct = default) => Task.FromResult(new NotificationResult(true, ["Fake"], []));
    public void Notify(NetworkEvent alert) => Notified.Add(alert);
    public Task<NotificationResult> SendEmailAsync(string s, string b, CancellationToken ct = default) => Task.FromResult(new NotificationResult(true, ["Email"], []));
}

public sealed class V22SettingsRoundTripTests
{
    [Fact]
    public void MonitorTargets_json_round_trip_preserves_kind_tcpport_and_port()
    {
        var settings = new AppSettings
        {
            MultiTargetEnabled = true,
            MonitorTargets =
            [
                new MonitorTarget { Name = "ping1", Host = "1.1.1.1", Kind = MonitorTargetKind.Ping, Port = 0 },
                new MonitorTarget { Name = "web", Host = "example.com", Kind = MonitorTargetKind.Http, HttpUrl = "https://example.com", Port = 0 },
                new MonitorTarget { Name = "ssh", Host = "10.0.0.5", Kind = MonitorTargetKind.TcpPort, Port = 22, Group = "servers", AlertsEnabled = false },
            ]
        };
        var json = JsonSerializer.Serialize(settings, AppSettings.JsonOptions);
        Assert.Contains("\"TcpPort\"", json);
        var back = JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions)!;
        Assert.Equal(3, back.MonitorTargets.Count);
        Assert.Equal(MonitorTargetKind.TcpPort, back.MonitorTargets[2].Kind);
        Assert.Equal(22, back.MonitorTargets[2].Port);
        Assert.Equal("servers", back.MonitorTargets[2].Group);
        Assert.False(back.MonitorTargets[2].AlertsEnabled);
        Assert.Equal(MonitorTargetKind.Http, back.MonitorTargets[1].Kind);
        Assert.Equal("https://example.com", back.MonitorTargets[1].HttpUrl);
    }
}

public sealed class V22MultiTargetGateTests
{
    [Fact]
    public void Switch_off_reason()
    {
        var r = MultiTargetGate.Evaluate(new AppSettings());
        Assert.False(r.CanStart); Assert.Contains("off", r.Reason); Assert.Contains("Settings", r.Reason);
    }
    [Fact]
    public void No_targets_reason()
    {
        var r = MultiTargetGate.Evaluate(new AppSettings { MultiTargetEnabled = true });
        Assert.False(r.CanStart); Assert.Contains("No multi-target targets", r.Reason);
    }
    [Fact]
    public void Blank_hosts_reason()
    {
        var r = MultiTargetGate.Evaluate(new AppSettings { MultiTargetEnabled = true, MonitorTargets = [new MonitorTarget { Name = "x", Host = "  " }] });
        Assert.False(r.CanStart); Assert.Contains("blank Host", r.Reason);
    }
    [Fact]
    public void Ok_when_usable_target()
    {
        var r = MultiTargetGate.Evaluate(new AppSettings { MultiTargetEnabled = true, MonitorTargets = [new MonitorTarget { Name = "x", Host = "1.1.1.1" }] });
        Assert.True(r.CanStart); Assert.Equal("", r.Reason);
    }
}

public sealed class V22NotificationGateTests
{
    private static NotificationSettings N(Action<NotificationSettings> c) { var n = new NotificationSettings(); c(n); return n; }

    [Fact]
    public void Master_off_is_a_reason()
        => Assert.Contains(NotificationService.EvaluateRealAlertGates(N(_ => { })), r => r.Contains("master", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void No_usable_channel_is_a_reason()
        => Assert.Contains(NotificationService.EvaluateRealAlertGates(N(n => n.Enabled = true)), r => r.Contains("No notification channel"));

    [Fact]
    public void Telegram_incomplete_is_a_reason()
    {
        var reasons = NotificationService.EvaluateRealAlertGates(N(n => { n.Enabled = true; n.TelegramEnabled = true; n.TelegramBotToken = "t"; }));
        Assert.Contains(reasons, r => r.Contains("Telegram") && r.Contains("blank"));
    }

    [Fact]
    public void Fully_configured_has_no_reasons()
        => Assert.Empty(NotificationService.EvaluateRealAlertGates(N(n => { n.Enabled = true; n.TelegramEnabled = true; n.TelegramBotToken = "t"; n.TelegramChatId = "1"; })));

    [Fact]
    public void Webhook_incomplete_and_smtp_incomplete_are_reasons()
    {
        var reasons = NotificationService.EvaluateRealAlertGates(N(n => { n.Enabled = true; n.WebhookEnabled = true; n.WebhookUrl = "not a url"; n.SmtpEnabled = true; }));
        Assert.Contains(reasons, r => r.Contains("Webhook"));
        Assert.Contains(reasons, r => r.Contains("SMTP"));
    }
}

public sealed class V22NotificationAttemptTests
{
    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") });
    }
    private static AppSettings Settings(Action<NotificationSettings> c) { var s = new AppSettings(); c(s.Notifications); return s; }
    private static NetworkEvent Alert() => new(DateTimeOffset.UtcNow, EventCategory.Connectivity, EventSeverity.Critical, "internet", "down", "down");

    [Fact]
    public async Task Real_send_records_successful_attempt()
    {
        var diag = new AppDiagnosticsLog();
        var svc = new NotificationService(new V22FakeSettings(Settings(n => { n.Enabled = true; n.TelegramEnabled = true; n.TelegramBotToken = "t"; n.TelegramChatId = "1"; })), new HttpClient(new Handler()), null, diag);
        NotificationAttempt? raised = null; svc.AttemptCompleted += (_, a) => raised = a;
        var result = await svc.SendAsync(Alert());
        Assert.True(result.Success);
        Assert.NotNull(svc.LastAttempt); Assert.False(svc.LastAttempt!.IsTest); Assert.True(svc.LastAttempt.Result.Success);
        Assert.Equal(svc.LastAttempt, raised);
        Assert.Contains(diag.Snapshot(), e => e.Category == DiagnosticsCategories.Notifications);
    }

    [Fact]
    public async Task Master_off_records_master_switch_off_attempt()
    {
        var svc = new NotificationService(new V22FakeSettings(Settings(n => { n.TelegramEnabled = true; n.TelegramBotToken = "t"; n.TelegramChatId = "1"; })), new HttpClient(new Handler()));
        var result = await svc.SendAsync(Alert());
        Assert.Equal(NotificationResult.MasterSwitchOff, result);
        Assert.NotNull(svc.LastAttempt); Assert.Equal(NotificationResult.MasterSwitchOff, svc.LastAttempt!.Result);
        Assert.NotEqual(NotificationResult.NoChannelsConfigured, result);
    }

    [Fact]
    public async Task Test_path_records_is_test_attempt()
    {
        var svc = new NotificationService(new V22FakeSettings(new AppSettings()), new HttpClient(new Handler()));
        var result = await svc.SendTestAsync(new NotificationSettings { TelegramEnabled = true, TelegramBotToken = "t", TelegramChatId = "1" });
        Assert.True(result.Success);
        Assert.NotNull(svc.LastAttempt); Assert.True(svc.LastAttempt!.IsTest);
    }

    [Fact]
    public void Diagnostics_log_is_a_capped_ring_newest_last()
    {
        var log = new AppDiagnosticsLog();
        for (var i = 0; i < 505; i++) log.Add("Test", $"m{i}");
        var snap = log.Snapshot();
        Assert.Equal(500, snap.Count);
        Assert.Equal("m5", snap[0].Message);
        Assert.Equal("m504", snap[^1].Message);
    }
}

public sealed class V22TelegramTests
{
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage>? OnGetUpdates;
        public Func<HttpRequestMessage, HttpResponseMessage>? OnSendMessage;
        public int DeleteWebhookCalls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path + request.RequestUri.Query);
            if (path.EndsWith("/deleteWebhook", StringComparison.Ordinal)) { DeleteWebhookCalls++; return Ok(); }
            if (path.EndsWith("/getUpdates", StringComparison.Ordinal)) return OnGetUpdates?.Invoke(request) ?? Ok("{\"ok\":true,\"result\":[]}");
            if (path.EndsWith("/sendMessage", StringComparison.Ordinal)) return OnSendMessage?.Invoke(request) ?? Ok();
            return Ok();
        }
        public static HttpResponseMessage Ok(string body = "{\"ok\":true}") => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private static TelegramStatusService Service(Handler h, AppDiagnosticsLog? diag = null, Func<string>? targets = null)
        => new(new V22FakeSettings(new AppSettings { Notifications = new NotificationSettings { TelegramEnabled = true, TelegramBotToken = "TOKEN", TelegramChatId = "555" } }),
            () => "STATUS", new HttpClient(h), targets, null, diag);

    [Fact]
    public async Task GetUpdates_409_triggers_deleteWebhook_and_sets_last_error()
    {
        var h = new Handler { OnGetUpdates = _ => new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("{}") } };
        var svc = Service(h);
        Assert.Equal(0, await svc.PollOnceAsync());
        Assert.Equal(1, h.DeleteWebhookCalls);
        Assert.NotNull(svc.LastError); Assert.Contains("409", svc.LastError);
        Assert.NotNull(svc.LastPollUtc);
    }

    [Fact]
    public async Task GetUpdates_non200_sets_last_error_without_token()
    {
        var h = new Handler { OnGetUpdates = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") } };
        var svc = Service(h);
        Assert.Equal(0, await svc.PollOnceAsync());
        Assert.Contains("401", svc.LastError); Assert.DoesNotContain("TOKEN", svc.LastError);
    }

    [Fact]
    public async Task Failed_reply_does_not_advance_offset_and_is_retried()
    {
        var sendAttempts = 0;
        var h = new Handler
        {
            OnGetUpdates = req =>
            {
                // Emulate Telegram: update 5 is only delivered while offset <= 5.
                return req.RequestUri!.Query.Contains("offset=6")
                    ? Handler.Ok("{\"ok\":true,\"result\":[]}")
                    : Handler.Ok("{\"ok\":true,\"result\":[{\"update_id\":5,\"message\":{\"chat\":{\"id\":555},\"text\":\"/status\"}}]}");
            },
            OnSendMessage = _ => { sendAttempts++; return sendAttempts == 1 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Handler.Ok(); }
        };
        var svc = Service(h);
        Assert.Equal(0, await svc.PollOnceAsync()); // reply failed -> no advance
        Assert.Equal(1, await svc.PollOnceAsync()); // same update retried, now succeeds
        Assert.Equal(2, sendAttempts);
        Assert.Equal(0, await svc.PollOnceAsync()); // offset now 6 -> nothing left
    }

    [Fact]
    public async Task Targets_answered_only_from_configured_chat()
    {
        var bodies = new List<string>();
        var h = new Handler
        {
            OnGetUpdates = _ => Handler.Ok("{\"ok\":true,\"result\":[{\"update_id\":1,\"message\":{\"chat\":{\"id\":555},\"text\":\"/targets\"}},{\"update_id\":2,\"message\":{\"chat\":{\"id\":777},\"text\":\"/targets\"}},{\"update_id\":3,\"message\":{\"chat\":{\"id\":555},\"text\":\"/report\"}}]}"),
            OnSendMessage = req => { bodies.Add(req.Content!.ReadAsStringAsync().Result); return Handler.Ok(); }
        };
        var svc = Service(h, targets: () => "TARGETS-TEXT");
        var replies = await svc.PollOnceAsync();
        Assert.Equal(2, replies); // /targets from 555 + /report from 555 (unavailable text); 777 ignored
        Assert.Contains(bodies, b => b.Contains("TARGETS-TEXT"));
        Assert.Contains(bodies, b => b.Contains("unavailable"));
    }

    [Fact]
    public void Command_parsing_targets_and_report()
    {
        Assert.True(TelegramCommandParsing.IsTargetsCommand("/targets"));
        Assert.True(TelegramCommandParsing.IsTargetsCommand("/targets@Bot"));
        Assert.False(TelegramCommandParsing.IsTargetsCommand("/targetsx"));
        Assert.True(TelegramCommandParsing.IsReportCommand("/report please"));
        Assert.False(TelegramCommandParsing.IsReportCommand("/status"));
    }
}

public sealed class V22DashboardCertificateTests
{
    [Fact]
    public void Ensure_certificate_creates_and_reuses_with_stable_thumbprint()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ndsp-cert-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (thumb1, pfx1) = DashboardCertificate.EnsureCertificate(dir);
            Assert.True(File.Exists(pfx1)); Assert.False(string.IsNullOrWhiteSpace(thumb1));
            var (thumb2, _) = DashboardCertificate.EnsureCertificate(dir);
            Assert.Equal(thumb1, thumb2);
            Assert.Equal(thumb1, DashboardCertificate.FindThumbprint(dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Netsh_commands_shape()
    {
        var cmds = DashboardCertificate.BuildNetshCommands("ABC123", 8787);
        Assert.Equal(2, cmds.Length);
        Assert.StartsWith("netsh http add sslcert ipport=0.0.0.0:8787 certhash=ABC123 appid={", cmds[0]);
        Assert.Equal("netsh http delete sslcert ipport=0.0.0.0:8787", cmds[1]);
    }
}

public sealed class V22LanDeviceWatcherTests
{
    private static DiscoveredDevice Dev(string ip, string mac) => new(ip, mac, "Vendor", "host-" + ip, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Fact]
    public async Task First_poll_silent_baseline_second_poll_join_alerts_and_leave_recorded()
    {
        var baseline = new DeviceBaseline();
        var recorder = new V22FakeRecorder(); var notifier = new V22FakeNotifications();
        var scans = new Queue<IReadOnlyList<DiscoveredDevice>>([
            [Dev("192.168.1.10", "AA:AA:AA:AA:AA:01"), Dev("192.168.1.11", "AA:AA:AA:AA:AA:02")],
            [Dev("192.168.1.11", "AA:AA:AA:AA:AA:02"), Dev("192.168.1.12", "AA:AA:AA:AA:AA:03")],
            [Dev("192.168.1.11", "AA:AA:AA:AA:AA:02"), Dev("192.168.1.12", "AA:AA:AA:AA:AA:03")]
        ]);
        var watcher = new LanDeviceWatcher(_ => Task.FromResult(scans.Dequeue()), baseline, recorder, notifier);
        var first = await watcher.PollOnceAsync(alertOnNew: true);
        Assert.False(first.BaselineInitialized); Assert.Equal(0, first.Joined); Assert.Empty(recorder.Events); Assert.Empty(notifier.Notified);

        var second = await watcher.PollOnceAsync(alertOnNew: true);
        Assert.True(second.BaselineInitialized); Assert.Equal(1, second.Joined); Assert.Equal(1, second.Left);
        Assert.Contains(recorder.Events, e => e.Severity == EventSeverity.Warning && e.Message.Contains("New device joined"));
        Assert.Contains(recorder.Events, e => e.Severity == EventSeverity.Informational && e.Message.Contains("left the network"));
        Assert.Equal(2, notifier.Notified.Count);

        // Third identical poll: departure must not be re-reported (baseline pruned).
        var third = await watcher.PollOnceAsync(alertOnNew: true);
        Assert.Equal(0, third.Joined); Assert.Equal(0, third.Left);
    }

    [Fact]
    public async Task AlertOnNew_false_records_but_does_not_notify()
    {
        var baseline = new DeviceBaseline();
        baseline.Save([Dev("192.168.1.10", "AA:AA:AA:AA:AA:01")]);
        var recorder = new V22FakeRecorder(); var notifier = new V22FakeNotifications();
        var watcher = new LanDeviceWatcher(_ => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([Dev("192.168.1.20", "AA:AA:AA:AA:AA:09")]), baseline, recorder, notifier);
        var result = await watcher.PollOnceAsync(alertOnNew: false);
        Assert.Equal(1, result.Joined);
        Assert.NotEmpty(recorder.Events);
        Assert.Empty(notifier.Notified);
    }
}

public sealed class V22TopologyDifferTests
{
    private static TopologyNode Node(string id, string ip, string? mac, TopologyNodeHealth health, double x = 0.5, double y = 0.5, string label = "dev")
        => new(id, label, ip, mac, "Lan", true, 10, x, y, health);
    private static TopologySnapshot Snap(params TopologyNode[] nodes) => new(new TopologyGraph(nodes, [], DateTimeOffset.UtcNow), DateTimeOffset.UtcNow);

    [Fact]
    public void Added_removed_changed()
    {
        var older = Snap(Node("lan_192.168.1.2", "192.168.1.2", "AA:01", TopologyNodeHealth.Ok), Node("lan_192.168.1.3", "192.168.1.3", "AA:02", TopologyNodeHealth.Ok));
        var newer = Snap(Node("lan_192.168.1.2", "192.168.1.2", "AA:01", TopologyNodeHealth.Critical), Node("lan_192.168.1.4", "192.168.1.4", "AA:03", TopologyNodeHealth.Ok));
        var diff = TopologyDiffer.Compare(older, newer);
        Assert.Single(diff.Added); Assert.Single(diff.Removed);
        Assert.Single(diff.Changed); Assert.Contains("health", diff.Changed[0]);
    }

    [Fact]
    public void Ip_change_under_same_mac_is_changed_not_add_remove()
    {
        var older = Snap(Node("lan_192.168.1.2", "192.168.1.2", "AA:01", TopologyNodeHealth.Ok));
        var newer = Snap(Node("lan_192.168.1.9", "192.168.1.9", "AA:01", TopologyNodeHealth.Ok));
        var diff = TopologyDiffer.Compare(older, newer);
        Assert.Empty(diff.Added); Assert.Empty(diff.Removed);
        Assert.Single(diff.Changed); Assert.Contains("address", diff.Changed[0]);
    }

    [Fact]
    public void Position_only_change_is_no_diff()
    {
        var older = Snap(Node("a", "192.168.1.2", "AA:01", TopologyNodeHealth.Ok, 0.1, 0.2));
        var newer = Snap(Node("a", "192.168.1.2", "AA:01", TopologyNodeHealth.Ok, 0.9, 0.8));
        Assert.True(TopologyDiffer.Compare(older, newer).IsEmpty);
    }

    [Fact]
    public void Snapshot_json_round_trip_preserves_graph()
    {
        var snap = Snap(Node("a", "192.168.1.2", "AA:01", TopologyNodeHealth.Warning));
        var back = TopologySnapshot.FromJson(snap.ToJson());
        Assert.NotNull(back);
        Assert.Equal(snap.TakenUtc, back!.TakenUtc);
        var node = Assert.Single(back.Graph.Nodes);
        Assert.Equal("AA:01", node.MacAddress); Assert.Equal(TopologyNodeHealth.Warning, node.Health);
    }
}

public sealed class V22SpeedQualityTests
{
    private static SpeedTestSettings S(bool enabled = true, double threshold = 30, int samples = 5)
        => new() { BaselineAlertEnabled = enabled, BaselineDropThresholdPercent = threshold, BaselineSampleCount = samples };
    private static List<SpeedTestPoint> Prev(params double[] downs)
        => downs.Select((d, i) => new SpeedTestPoint(DateTimeOffset.UtcNow.AddHours(-i), d, 50)).ToList();

    [Fact]
    public void Drop_above_threshold_alerts_with_median_baseline()
    {
        // median of [100, 90, 110] = 100; current 60 = 40% drop
        var ev = SpeedQualityEvaluator.Evaluate(Prev(100, 90, 110), new SpeedTestPoint(DateTimeOffset.UtcNow, 60, 50), S());
        Assert.NotNull(ev); Assert.Equal(EventCategory.Bandwidth, ev!.Category); Assert.Equal(EventSeverity.Warning, ev.Severity);
        Assert.Contains("download", ev.Message); Assert.Contains("40%", ev.Message);
    }

    [Fact]
    public void Drop_below_threshold_is_null()
        => Assert.Null(SpeedQualityEvaluator.Evaluate(Prev(100, 100, 100), new SpeedTestPoint(DateTimeOffset.UtcNow, 85, 50), S()));

    [Fact]
    public void Fewer_than_two_previous_is_null()
        => Assert.Null(SpeedQualityEvaluator.Evaluate(Prev(100), new SpeedTestPoint(DateTimeOffset.UtcNow, 10, 50), S()));

    [Fact]
    public void Disabled_is_null()
        => Assert.Null(SpeedQualityEvaluator.Evaluate(Prev(100, 100, 100), new SpeedTestPoint(DateTimeOffset.UtcNow, 10, 50), S(enabled: false)));

    [Fact]
    public void Upload_worst_direction_is_reported()
    {
        var prev = new List<SpeedTestPoint> { new(DateTimeOffset.UtcNow.AddHours(-1), 100, 100), new(DateTimeOffset.UtcNow.AddHours(-2), 100, 100), new(DateTimeOffset.UtcNow.AddHours(-3), 100, 100) };
        var ev = SpeedQualityEvaluator.Evaluate(prev, new SpeedTestPoint(DateTimeOffset.UtcNow, 100, 40), S());
        Assert.NotNull(ev); Assert.Contains("upload", ev!.Message);
    }
}

public sealed class V22EncryptedDnsTests
{
    // Builds a minimal valid A-record response for whatever request was sent.
    private static byte[] BuildResponse(byte[] request, string ip)
    {
        using var ms = new MemoryStream();
        ms.Write(request, 0, 2); // id
        ms.Write([0x81, 0x80]); // flags
        ms.Write([0, 1, 0, 1, 0, 0, 0, 0]); // qd=1 an=1
        ms.Write(request, 12, request.Length - 12); // question
        ms.Write([0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4]); // answer header
        ms.Write(IPAddress.Parse(ip).GetAddressBytes());
        return ms.ToArray();
    }

    private sealed class DohHandler : HttpMessageHandler
    {
        public string? ContentType; public byte[]? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Body = await request.Content!.ReadAsByteArrayAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BuildResponse(Body, "1.2.3.4")) };
        }
    }

    [Fact]
    public async Task Doh_posts_dns_message_and_parses_response()
    {
        var handler = new DohHandler();
        var resolver = new EncryptedDnsResolver(new HttpClient(handler));
        var answer = await resolver.QueryDohAsync("https://cloudflare-dns.com/dns-query", "example.com", "A");
        Assert.True(answer.Success, answer.Error);
        Assert.Contains("1.2.3.4", answer.Answers);
        Assert.Equal("application/dns-message", handler.ContentType);
    }

    [Fact]
    public async Task Doh_catalog_values_and_iranian_nulls()
    {
        Assert.Equal("https://cloudflare-dns.com/dns-query", KnownDnsResolvers.Find("Cloudflare")!.DohEndpoint);
        Assert.Equal("one.one.one.one", KnownDnsResolvers.Find("Cloudflare")!.DotHostname);
        Assert.Equal("https://dns.google/dns-query", KnownDnsResolvers.Find("Google")!.DohEndpoint);
        Assert.Equal("dns.google", KnownDnsResolvers.Find("Google")!.DotHostname);
        Assert.Equal("https://dns.quad9.net/dns-query", KnownDnsResolvers.Find("Quad9")!.DohEndpoint);
        Assert.Equal("dns.quad9.net", KnownDnsResolvers.Find("Quad9")!.DotHostname);
        foreach (var name in new[] { "Shecan", "Electro", "Radar" })
        {
            Assert.Null(KnownDnsResolvers.Find(name)!.DohEndpoint);
            Assert.Null(KnownDnsResolvers.Find(name)!.DotHostname);
        }
        var resolver = new EncryptedDnsResolver(new HttpClient(new DohHandler()));
        var answer = await resolver.QueryDohAsync(KnownDnsResolvers.Find("Shecan")!, "example.com");
        Assert.False(answer.Success); Assert.Contains("does not publish", answer.Error);
    }

    private sealed class FakeDotStream : Stream
    {
        private readonly MemoryStream _request = new();
        private byte[]? _response; private int _pos;
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin l) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _request.Write(buffer, offset, count);
        public override int Read(byte[] buffer, int offset, int count)
        {
            _response ??= BuildFramedResponse();
            var n = Math.Min(count, _response.Length - _pos);
            Array.Copy(_response, _pos, buffer, offset, n); _pos += n; return n;
        }
        private byte[] BuildFramedResponse()
        {
            var req = _request.ToArray();
            var message = req[2..]; // strip DoT length prefix
            var response = BuildResponse(message, "5.6.7.8");
            var framed = new byte[response.Length + 2];
            framed[0] = (byte)(response.Length >> 8); framed[1] = (byte)response.Length;
            response.CopyTo(framed, 2);
            return framed;
        }
    }

    [Fact]
    public async Task Dot_framing_via_loopback_seam()
    {
        var resolver = new EncryptedDnsResolver(null, (_, _, _) => Task.FromResult<Stream>(new FakeDotStream()));
        var answer = await resolver.QueryDotAsync("one.one.one.one", "example.com", "A");
        Assert.True(answer.Success, answer.Error);
        Assert.Contains("5.6.7.8", answer.Answers);
    }
}

public sealed class V22DnsLeakCheckTests
{
    private static DnsAnswer A(string resolver, bool ok, params string[] answers)
        => new("probe.example", "A", resolver, ok, 10, answers, ok ? null : "fail", DateTimeOffset.UtcNow);

    [Fact]
    public void Consistent_when_system_matches_configured()
        => Assert.Equal(DnsLeakVerdict.Consistent, DnsLeakCheck.Evaluate(A("System", true, "1.2.3.4"), [A("1.1.1.1", true, "1.2.3.4")]).Verdict);

    [Fact]
    public void Suspicious_when_system_answers_differ_from_all_configured()
        => Assert.Equal(DnsLeakVerdict.SuspiciousDifferentResolver, DnsLeakCheck.Evaluate(A("System", true, "9.9.9.9"), [A("1.1.1.1", true, "1.2.3.4")]).Verdict);

    [Fact]
    public void Suspicious_when_configured_unreachable_but_system_resolves()
        => Assert.Equal(DnsLeakVerdict.SuspiciousDifferentResolver, DnsLeakCheck.Evaluate(A("System", true, "1.2.3.4"), [A("1.1.1.1", false)]).Verdict);

    [Fact]
    public void Inconclusive_when_system_fails_or_no_configured()
    {
        Assert.Equal(DnsLeakVerdict.Inconclusive, DnsLeakCheck.Evaluate(A("System", false), [A("1.1.1.1", true, "1.2.3.4")]).Verdict);
        Assert.Equal(DnsLeakVerdict.Inconclusive, DnsLeakCheck.Evaluate(A("System", true, "1.2.3.4"), []).Verdict);
    }

    [Fact]
    public async Task CheckAsync_exceptions_become_inconclusive()
    {
        var result = await DnsLeakCheck.CheckAsync("probe.example", ["1.1.1.1"],
            (_, _) => throw new InvalidOperationException("boom"),
            _ => throw new InvalidOperationException("boom"));
        Assert.Equal(DnsLeakVerdict.Inconclusive, result.Verdict);
    }

    [Fact]
    public async Task CheckAsync_uses_delegates()
    {
        var result = await DnsLeakCheck.CheckAsync("probe.example", ["1.1.1.1"],
            (server, _) => Task.FromResult(A(server, true, "1.2.3.4")),
            _ => Task.FromResult(A("System", true, "1.2.3.4")));
        Assert.Equal(DnsLeakVerdict.Consistent, result.Verdict);
    }
}

public sealed class V22SnmpLiveAgentConfigTests
{
    [Fact]
    public void Unset_or_malformed_env_is_not_parseable()
    {
        Assert.False(SnmpLiveAgentConfig.TryParse(null, out _, out var e1)); Assert.Contains("not set", e1);
        Assert.False(SnmpLiveAgentConfig.TryParse("", out _, out _));
        Assert.False(SnmpLiveAgentConfig.TryParse("host:notaport:user:pw:pw", out _, out _));
        Assert.False(SnmpLiveAgentConfig.TryParse("host:1161:user:pw", out _, out _));
        Assert.False(SnmpLiveAgentConfig.TryParse("host:1161::pw:pw", out _, out _));
    }

    [Fact]
    public void Valid_env_parses_to_v3_sha256_aes128_device()
    {
        Assert.True(SnmpLiveAgentConfig.TryParse("127.0.0.1:1161:monitor:authpass123:privpass123", out var device, out _));
        Assert.Equal("127.0.0.1", device.Host); Assert.Equal(1161, device.Port);
        Assert.Equal(SnmpProtocolVersion.V3, device.Version);
        Assert.Equal(SnmpAuthProtocol.Sha256, device.AuthProtocol);
        Assert.Equal(SnmpPrivProtocol.Aes128, device.PrivProtocol);
        Assert.Equal("monitor", device.SecurityName);
    }
}
