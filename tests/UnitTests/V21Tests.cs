using System.Net;
using System.Net.Sockets;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Monitoring;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v2.1.0: smart outage correlation — pure predicate thresholds and
/// the transition-only state machine (one alert in, one on recovery).</summary>
public sealed class OutageCorrelatorTests
{
    private static TargetStatusSnapshot Snap(string name, TargetStatus status) =>
        new(name, name + ".local", "g", status, status == TargetStatus.Down ? null : 20, DateTimeOffset.UtcNow, 0);

    private static List<TargetStatusSnapshot> Round(int total, int down) =>
        [.. Enumerable.Range(1, total).Select(i => Snap("t" + i, i <= down ? TargetStatus.Down : TargetStatus.Ok))];

    [Fact]
    public void Predicate_requires_three_targets_three_down_and_sixty_percent()
    {
        Assert.False(OutageCorrelator.IsMassOutage(Round(2, 2)));   // too few targets
        Assert.False(OutageCorrelator.IsMassOutage(Round(5, 2)));   // too few down
        Assert.False(OutageCorrelator.IsMassOutage(Round(6, 3)));   // 50% < 60%
        Assert.True(OutageCorrelator.IsMassOutage(Round(5, 3)));    // 60%, 3 down
        Assert.True(OutageCorrelator.IsMassOutage(Round(4, 4)));    // everything down
    }

    [Fact]
    public void Evaluate_alerts_once_on_entry_and_once_on_recovery()
    {
        var correlator = new OutageCorrelator();
        var now = DateTimeOffset.UtcNow;

        Assert.Null(correlator.Evaluate(Round(5, 0), now));
        var outage = correlator.Evaluate(Round(5, 4), now);
        Assert.NotNull(outage);
        Assert.Contains("ISP/uplink", outage!.Message);
        Assert.True(correlator.InOutage);

        // Still in outage: no repeat alerts.
        Assert.Null(correlator.Evaluate(Round(5, 5), now));
        Assert.Null(correlator.Evaluate(Round(5, 3), now));

        var recovery = correlator.Evaluate(Round(5, 1), now);
        Assert.NotNull(recovery);
        Assert.Contains("restored", recovery!.Message);
        Assert.False(correlator.InOutage);
    }
}

/// <summary>v2.1.0: TCP port probe against real loopback sockets, and the
/// multi-target monitor driving a TcpPort target end to end.</summary>
public sealed class TcpPortProbeTests
{
    [Fact]
    public async Task Open_loopback_port_is_reachable_with_latency()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var outcome = await TcpPortProbe.ProbeAsync("127.0.0.1", port, 2000, DateTimeOffset.UtcNow);
            Assert.True(outcome.Reachable);
            Assert.NotNull(outcome.LatencyMs);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task Closed_loopback_port_is_down_with_reason()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var outcome = await TcpPortProbe.ProbeAsync("127.0.0.1", port, 2000, DateTimeOffset.UtcNow);
        Assert.False(outcome.Reachable);
        Assert.NotNull(outcome.Error);
    }
}

/// <summary>v2.1.0: bufferbloat grading bands and median helper.</summary>
public sealed class BufferbloatGraderTests
{
    [Theory]
    [InlineData(0, "A+")]
    [InlineData(5, "A+")]
    [InlineData(6, "A")]
    [InlineData(30, "A")]
    [InlineData(31, "B")]
    [InlineData(60, "B")]
    [InlineData(61, "C")]
    [InlineData(200, "C")]
    [InlineData(201, "D")]
    [InlineData(400, "D")]
    [InlineData(401, "F")]
    public void Grade_bands(double addedMs, string expected) =>
        Assert.Equal(expected, BufferbloatGrader.Grade(addedMs));

    [Fact]
    public void GradeFor_uses_worst_loaded_leg_and_handles_missing_data()
    {
        Assert.Equal("A", BufferbloatGrader.GradeFor(20, 45, 30));  // +25
        Assert.Equal("C", BufferbloatGrader.GradeFor(20, 30, 150)); // +130
        Assert.Equal("N/A", BufferbloatGrader.GradeFor(0, 50, 50));
        Assert.Equal("N/A", BufferbloatGrader.GradeFor(20, 0, 0));
    }

    [Fact]
    public void MedianOrZero_ignores_failed_samples()
    {
        Assert.Equal(0, BufferbloatGrader.MedianOrZero([]));
        Assert.Equal(0, BufferbloatGrader.MedianOrZero([0.0, -1.0]));
        Assert.Equal(20, BufferbloatGrader.MedianOrZero([10.0, 30.0, 20.0]));
        Assert.Equal(25, BufferbloatGrader.MedianOrZero([10.0, 40.0]));
    }
}

/// <summary>v2.1.0: DNS resolver catalog (Iranian providers) and benchmark merge.</summary>
public sealed class KnownDnsResolversTests
{
    [Fact]
    public void Catalog_has_the_iranian_providers_with_published_addresses()
    {
        var shecan = KnownDnsResolvers.Find("shecan");
        Assert.NotNull(shecan);
        Assert.Equal("178.22.122.100", shecan!.Primary);
        Assert.Equal("185.51.200.2", shecan.Secondary);

        var electro = KnownDnsResolvers.Find("Electro");
        Assert.Equal("78.157.42.100", electro!.Primary);
        Assert.Equal("78.157.42.101", electro.Secondary);

        var radar = KnownDnsResolvers.Find("RADAR");
        Assert.Equal("10.202.10.10", radar!.Primary);

        Assert.Equal(3, KnownDnsResolvers.Iranian.Count);
        Assert.Null(KnownDnsResolvers.Find("no-such-resolver"));
    }

    [Fact]
    public void BenchmarkResolvers_keeps_configured_and_appends_catalog_without_duplicates()
    {
        var merged = KnownDnsResolvers.BenchmarkResolvers(["System", "1.1.1.1"]);
        Assert.Equal("System", merged[0]);
        Assert.Equal("1.1.1.1", merged[1]);
        Assert.Contains("178.22.122.100", merged);
        Assert.Contains("78.157.42.100", merged);
        Assert.Equal(merged.Count, merged.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}

/// <summary>v2.1.0: system DNS apply — netsh argument building and adapter choice.</summary>
public sealed class SystemDnsServiceTests
{
    [Fact]
    public void BuildSetArguments_primary_only_and_with_secondary()
    {
        Assert.Equal(
            "interface ipv4 set dnsservers name=\"Wi-Fi\" static 178.22.122.100 primary",
            SystemDnsService.BuildSetArguments("Wi-Fi", ["178.22.122.100"]));
        var both = SystemDnsService.BuildSetArguments("Wi-Fi", ["178.22.122.100", "185.51.200.2"]);
        Assert.Contains("static 178.22.122.100 primary", both);
        Assert.Contains("add dnsservers name=\"Wi-Fi\" 185.51.200.2 index=2", both);
    }

    [Fact]
    public void BuildRestoreArguments_hands_dns_back_to_dhcp() =>
        Assert.Equal("interface ipv4 set dnsservers name=\"Ethernet\" source=dhcp",
            SystemDnsService.BuildRestoreArguments("Ethernet"));

    [Fact]
    public void PickAdapter_prefers_up_non_loopback_with_gateway()
    {
        var adapters = new[]
        {
            ("Loopback", true, true, false),
            ("Wi-Fi (no gateway)", true, false, false),
            ("Ethernet", true, false, true),
            ("Old adapter", false, false, true)
        };
        Assert.Equal("Ethernet", SystemDnsService.PickAdapter(adapters));
        Assert.Null(SystemDnsService.PickAdapter([("Loopback", true, true, false)]));
    }
}

/// <summary>v2.1.0: SNMP v3 configuration validation happens before any
/// network I/O and surfaces as a clean unreachable result.</summary>
public sealed class SnmpV3ConfigTests
{
    private static async Task<string?> PollError(SnmpDevice device)
    {
        var service = new SnmpMonitorService(TimeSpan.FromMilliseconds(300));
        var status = await service.PollAsync(device);
        Assert.False(status.Reachable);
        return status.Error;
    }

    [Fact]
    public async Task V3_without_security_name_is_a_config_error()
    {
        var error = await PollError(new SnmpDevice
        {
            Name = "sw", Host = "127.0.0.1", Version = SnmpProtocolVersion.V3
        });
        Assert.Contains("security name", error);
    }

    [Fact]
    public async Task V3_privacy_without_auth_is_a_config_error()
    {
        var error = await PollError(new SnmpDevice
        {
            Name = "sw", Host = "127.0.0.1", Version = SnmpProtocolVersion.V3,
            SecurityName = "monitor", PrivProtocol = SnmpPrivProtocol.Aes128, PrivPassword = "privpass123"
        });
        Assert.Contains("privacy requires an authentication protocol", error);
    }

    [Fact]
    public async Task V3_auth_without_password_is_a_config_error()
    {
        var error = await PollError(new SnmpDevice
        {
            Name = "sw", Host = "127.0.0.1", Version = SnmpProtocolVersion.V3,
            SecurityName = "monitor", AuthProtocol = SnmpAuthProtocol.Sha256
        });
        Assert.Contains("password is empty", error);
    }
}

/// <summary>v2.1.0: Telegram /status command parsing — only the configured
/// chat's /status is answered, and malformed payloads never throw.</summary>
public sealed class TelegramCommandParsingTests
{
    [Theory]
    [InlineData("/status", true)]
    [InlineData("/status@MyBot", true)]
    [InlineData("/status please", true)]
    [InlineData("  /STATUS ", true)]
    [InlineData("/statusx", false)]
    [InlineData("status", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsStatusCommand_matches_only_the_real_command(string? text, bool expected) =>
        Assert.Equal(expected, TelegramCommandParsing.IsStatusCommand(text));

    [Fact]
    public void ParseUpdates_reads_messages_and_skips_the_rest()
    {
        const string json = """
        {"ok":true,"result":[
          {"update_id":10,"message":{"chat":{"id":555},"text":"/status"}},
          {"update_id":11,"edited_message":{"chat":{"id":555},"text":"/status"}},
          {"update_id":12,"message":{"chat":{"id":999},"text":"hello"}}
        ]}
        """;
        var updates = TelegramCommandParsing.ParseUpdates(json);
        Assert.Equal(2, updates.Count);
        Assert.Equal(10, updates[0].UpdateId);
        Assert.Equal("555", updates[0].ChatId);
        Assert.Equal("/status", updates[0].Text);
        Assert.Equal("999", updates[1].ChatId);
    }

    [Fact]
    public void ParseUpdates_tolerates_garbage()
    {
        Assert.Empty(TelegramCommandParsing.ParseUpdates(null));
        Assert.Empty(TelegramCommandParsing.ParseUpdates("not json"));
        Assert.Empty(TelegramCommandParsing.ParseUpdates("{}"));
    }
}

/// <summary>v2.1.0: Telegram status service answers only the configured chat.</summary>
public sealed class TelegramStatusServiceTests
{
    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; } = new()
        {
            Notifications = new NotificationSettings
            {
                Enabled = true, TelegramEnabled = true,
                TelegramBotToken = "TESTTOKEN", TelegramChatId = "555"
            }
        };
        public string SettingsFilePath => "settings.json";
        public event EventHandler<AppSettings>? SettingsChanged;
        public AppSettings Load() => Current;
        public (bool Valid, string Error) Save(AppSettings settings)
        {
            SettingsChanged?.Invoke(this, settings);
            return (true, "");
        }
        public AppSettings Reset() => new();
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public List<string> SentBodies = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal))
            {
                const string updates = """
                {"ok":true,"result":[
                  {"update_id":1,"message":{"chat":{"id":555},"text":"/status"}},
                  {"update_id":2,"message":{"chat":{"id":777},"text":"/status"}},
                  {"update_id":3,"message":{"chat":{"id":555},"text":"hello"}}
                ]}
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(updates)
                });
            }
            SentBodies.Add(request.Content!.ReadAsStringAsync(ct).Result);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}")
            });
        }
    }

    [Fact]
    public async Task PollOnce_replies_only_to_configured_chat_status()
    {
        var handler = new ScriptedHandler();
        using var http = new HttpClient(handler);
        using var service = new TelegramStatusService(new FakeSettings(), () => "STATUS-TEXT", http);
        var replies = await service.PollOnceAsync();
        Assert.Equal(1, replies);
        Assert.Single(handler.SentBodies);
        Assert.Contains("STATUS-TEXT", handler.SentBodies[0]);
        Assert.Contains("\"555\"", handler.SentBodies[0]);
    }
}

/// <summary>v2.1.0: topology health bands.</summary>
public sealed class TopologyHealthTests
{
    [Fact]
    public void Classify_bands()
    {
        Assert.Equal(TopologyNodeHealth.Down, TopologyHealth.Classify(false, null));
        Assert.Equal(TopologyNodeHealth.Down, TopologyHealth.Classify(false, 10));
        Assert.Equal(TopologyNodeHealth.Ok, TopologyHealth.Classify(true, null));
        Assert.Equal(TopologyNodeHealth.Ok, TopologyHealth.Classify(true, 149));
        Assert.Equal(TopologyNodeHealth.Warning, TopologyHealth.Classify(true, 150));
        Assert.Equal(TopologyNodeHealth.Warning, TopologyHealth.Classify(true, 399));
        Assert.Equal(TopologyNodeHealth.Critical, TopologyHealth.Classify(true, 400));
    }
}

/// <summary>v2.1.0: dashboard widget ordering helper.</summary>
public sealed class WidgetOrderTests
{
    [Fact]
    public void Apply_puts_saved_first_and_keeps_the_rest_stable()
    {
        var items = new[] { "A", "B", "C", "D" };
        var ordered = WidgetOrder.Apply(items, x => x, ["C", "A"]);
        Assert.Equal(["C", "A", "B", "D"], ordered);
    }

    [Fact]
    public void Apply_ignores_unknown_keys_and_empty_order()
    {
        var items = new[] { "A", "B" };
        Assert.Equal(items, WidgetOrder.Apply(items, x => x, ["ZZZ"]));
        Assert.Equal(items, WidgetOrder.Apply(items, x => x, []));
        Assert.Equal(items, WidgetOrder.Apply(items, x => x, null));
    }
}
