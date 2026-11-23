using System.Net;
using System.Net.Http;
using System.Text;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v2.0.0 — LAN discovery: CIDR math, ARP parsing, baseline diff and persistence.</summary>
public sealed class LanDiscoveryCidrTests
{
    [Fact]
    public void ParseCidr_MasksOffHostBits()
    {
        var parsed = LanDiscoveryService.ParseCidr("192.168.1.37/24");
        Assert.Equal("192.168.1.0", parsed.NetworkAddress.ToString());
        Assert.Equal(24, parsed.PrefixLength);
        Assert.Equal("192.168.1.0/24", parsed.Cidr);
        Assert.Equal("192.168.1.255", parsed.BroadcastAddress.ToString());
    }

    [Fact]
    public void EnumerateHosts_Slash24_SkipsNetworkAndBroadcast()
    {
        var hosts = LanDiscoveryService.EnumerateHosts("192.168.1.0/24");
        Assert.Equal(254, hosts.Count);
        Assert.Equal("192.168.1.1", hosts[0].ToString());
        Assert.Equal("192.168.1.254", hosts[^1].ToString());
        Assert.DoesNotContain(hosts, h => h.ToString() is "192.168.1.0" or "192.168.1.255");
    }

    [Fact]
    public void EnumerateHosts_Slash30_HasTwoUsableHosts()
    {
        var hosts = LanDiscoveryService.EnumerateHosts("10.0.0.0/30");
        Assert.Equal(["10.0.0.1", "10.0.0.2"], hosts.Select(h => h.ToString()).ToArray());
    }

    [Fact]
    public void EnumerateHosts_Slash31_AndSlash32_ReturnAllAddresses()
    {
        Assert.Equal(2, LanDiscoveryService.EnumerateHosts("10.0.0.0/31").Count);
        var single = LanDiscoveryService.EnumerateHosts("10.0.0.5/32");
        Assert.Equal(["10.0.0.5"], single.Select(h => h.ToString()).ToArray());
    }

    [Fact]
    public void EnumerateHosts_LargerThanSlash22_IsCappedAt1022()
    {
        var hosts = LanDiscoveryService.EnumerateHosts("10.0.0.0/16");
        Assert.Equal(LanDiscoveryService.MaxHosts, hosts.Count);
        Assert.Equal(1022, hosts.Count);
        Assert.Equal("10.0.0.1", hosts[0].ToString());
        // Exactly a /22 is not truncated.
        Assert.Equal(1022, LanDiscoveryService.EnumerateHosts("172.16.0.0/22").Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.1.0")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/-1")]
    [InlineData("not-an-ip/24")]
    [InlineData("999.168.1.0/24")]
    [InlineData("::1/64")]
    [InlineData("192.168.1.0/abc")]
    public void ParseCidr_Invalid_ThrowsAndTryParseFails(string cidr)
    {
        Assert.Throws<ArgumentException>(() => LanDiscoveryService.ParseCidr(cidr));
        Assert.False(LanDiscoveryService.TryParseCidr(cidr, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.NotEqual("", error);
        Assert.Throws<ArgumentException>(() => LanDiscoveryService.EnumerateHosts(cidr));
    }

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.0", true)]   // network address is inside
    [InlineData("192.168.1.0/24", "192.168.1.255", true)] // broadcast is inside
    [InlineData("192.168.1.0/24", "192.168.1.42", true)]
    [InlineData("192.168.1.0/24", "192.168.2.1", false)]
    [InlineData("10.0.0.0/8", "10.255.255.255", true)]
    [InlineData("10.0.0.0/8", "11.0.0.1", false)]
    [InlineData("192.168.1.0/24", "not-an-ip", false)]
    public void SubnetContains_ChecksMembership(string cidr, string address, bool expected)
    {
        Assert.Equal(expected, LanDiscoveryService.SubnetContains(cidr, address));
        if (IPAddress.TryParse(address, out var ip))
            Assert.Equal(expected, LanDiscoveryService.SubnetContains(cidr, ip));
    }

    [Fact]
    public void ResolveScanCidr_UsesSubnetOverride()
    {
        var cidr = LanDiscoveryService.ResolveScanCidr(new DiscoverySettings { SubnetOverride = "192.168.5.77/24" });
        Assert.Equal("192.168.5.0/24", cidr);
        Assert.Throws<ArgumentException>(() =>
            LanDiscoveryService.ResolveScanCidr(new DiscoverySettings { SubnetOverride = "bogus" }));
    }
}

public sealed class LanDiscoveryArpTests
{
    private const string SampleArpDump = """
Interface: 192.168.1.10 --- 0x6
  Internet Address      Physical Address      Type
  192.168.1.1           00-11-22-33-44-55     dynamic
  192.168.1.20          b8-27-eb-aa-bb-cc     dynamic
  192.168.1.21          B8-27-EB-11-22-33     static
  192.168.1.255         ff-ff-ff-ff-ff-ff     static
  224.0.0.22            01-00-5e-00-00-16     static
  192.168.1.30          incomplete            dynamic

Interface: 10.0.0.5 --- 0xb
  Internet Address      Physical Address      Type
  10.0.0.1              52-54-00-12-34-56     dynamic
""";

    [Fact]
    public void ParseArpTable_ParsesWindowsDumpAndNormalizesMacs()
    {
        var table = LanDiscoveryService.ParseArpTable(SampleArpDump);
        Assert.Equal("00:11:22:33:44:55", table["192.168.1.1"]);
        Assert.Equal("B8:27:EB:AA:BB:CC", table["192.168.1.20"]);
        Assert.Equal("B8:27:EB:11:22:33", table["192.168.1.21"]);
        Assert.Equal("52:54:00:12:34:56", table["10.0.0.1"]);
    }

    [Fact]
    public void ParseArpTable_SkipsBroadcastMulticastAndIncomplete()
    {
        var table = LanDiscoveryService.ParseArpTable(SampleArpDump);
        Assert.False(table.ContainsKey("192.168.1.255"));
        Assert.False(table.ContainsKey("224.0.0.22"));
        Assert.False(table.ContainsKey("192.168.1.30"));
        Assert.Equal(4, table.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no addresses here")]
    public void ParseArpTable_EmptyOrGarbage_ReturnsEmpty(string? output)
    {
        Assert.Empty(LanDiscoveryService.ParseArpTable(output));
    }

    [Fact]
    public void ParseArpTable_ParsedMacResolvesVendorViaOuiLookup()
    {
        var table = LanDiscoveryService.ParseArpTable(SampleArpDump);
        // B8:27:EB is a Raspberry Pi OUI in OuiVendorLookup.
        Assert.Equal("Raspberry Pi", OuiVendorLookup.Lookup(table["192.168.1.20"]));
    }
}

public sealed class DeviceBaselineTests
{
    private static DiscoveredDevice Device(string ip, string? mac, string? hostname = null) =>
        new(ip, mac, mac is null ? null : OuiVendorLookup.Lookup(mac), hostname,
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow);

    [Fact]
    public void Diff_NewMissingAndUnchanged()
    {
        var baseline = new[]
        {
            Device("192.168.1.1", "00:11:22:33:44:55"),
            Device("192.168.1.20", "B8:27:EB:AA:BB:CC"),
            Device("192.168.1.30", "00:0C:29:11:22:33"),
        };
        var current = new[]
        {
            Device("192.168.1.1", "00:11:22:33:44:55"),  // unchanged
            Device("192.168.1.20", "B8:27:EB:AA:BB:CC"), // unchanged
            Device("192.168.1.40", "5C:CF:7F:00:11:22"), // new
        };

        var (newDevices, missingDevices) = DeviceBaseline.Diff(baseline, current);
        Assert.Equal(["192.168.1.40"], newDevices.Select(d => d.Ip).ToArray());
        Assert.Equal(["192.168.1.30"], missingDevices.Select(d => d.Ip).ToArray());
    }

    [Fact]
    public void Diff_IdenticalScans_HasNoChanges()
    {
        var devices = new[] { Device("192.168.1.1", "00:11:22:33:44:55"), Device("192.168.1.2", null) };
        var (newDevices, missingDevices) = DeviceBaseline.Diff(devices, devices);
        Assert.Empty(newDevices);
        Assert.Empty(missingDevices);
    }

    [Fact]
    public void Diff_SameMacWithNewIp_IsNotNew()
    {
        // DHCP reassignment: same MAC, different IP must not re-flag the device.
        var baseline = new[] { Device("192.168.1.20", "B8:27:EB:AA:BB:CC") };
        var current = new[] { Device("192.168.1.55", "b8-27-eb-aa-bb-cc") };
        var (newDevices, missingDevices) = DeviceBaseline.Diff(baseline, current);
        Assert.Empty(newDevices);
        Assert.Empty(missingDevices);
    }

    [Fact]
    public void Diff_EmptyBaseline_EverythingIsNew()
    {
        var current = new[] { Device("192.168.1.1", "00:11:22:33:44:55") };
        var (newDevices, missingDevices) = DeviceBaseline.Diff([], current);
        Assert.Single(newDevices);
        Assert.Empty(missingDevices);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsThroughJsonFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "baseline.json");
        try
        {
            var devices = new[]
            {
                Device("192.168.1.1", "00:11:22:33:44:55", "router"),
                Device("192.168.1.20", "B8:27:EB:AA:BB:CC", null),
            };
            var baseline = new DeviceBaseline(path);
            Assert.Empty(baseline.Devices); // file does not exist yet
            baseline.Save(devices);
            Assert.True(File.Exists(path));

            var reloaded = new DeviceBaseline(path);
            Assert.Equal(2, reloaded.Devices.Count);
            Assert.Equal("192.168.1.1", reloaded.Devices[0].Ip);
            Assert.Equal("00:11:22:33:44:55", reloaded.Devices[0].Mac);
            Assert.Equal("router", reloaded.Devices[0].Hostname);
            Assert.Equal(devices[0].FirstSeenUtc, reloaded.Devices[0].FirstSeenUtc);

            // Instance diff against the persisted baseline.
            var (newDevices, _) = reloaded.Diff([Device("192.168.1.99", "00:0C:29:99:99:99")]);
            Assert.Single(newDevices);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Load_CorruptFile_YieldsEmptyBaseline()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "baseline.json");
        try
        {
            File.WriteAllText(path, "{ this is not json");
            var baseline = new DeviceBaseline(path);
            Assert.Empty(baseline.Devices);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>v2.0.0 — Speed test: Mbps math, download URI building, measurement and history.</summary>
public sealed class SpeedTestMathTests
{
    [Theory]
    [InlineData(1_000_000, 1.0, 8.0)]       // 1 MB in 1 s = 8 Mbps
    [InlineData(25_000_000, 2.0, 100.0)]    // 25 MB in 2 s = 100 Mbps
    [InlineData(12_500_000, 1.0, 100.0)]
    [InlineData(0, 1.0, 0.0)]
    [InlineData(1_000_000, 0.0, 0.0)]       // zero elapsed must not divide by zero
    public void ComputeMbps_ConvertsBytesAndElapsed(long bytes, double seconds, double expected)
    {
        Assert.Equal(expected, SpeedTestService.ComputeMbps(bytes, TimeSpan.FromSeconds(seconds)), precision: 6);
        Assert.Equal(expected, SpeedTestService.ComputeMbps(bytes, seconds), precision: 6);
    }

    [Fact]
    public void ComputeMbps_NegativeElapsed_IsZero()
    {
        Assert.Equal(0, SpeedTestService.ComputeMbps(1_000_000, TimeSpan.FromSeconds(-1)));
    }

    [Theory]
    [InlineData("https://speed.cloudflare.com/__down", 25_000_000, "https://speed.cloudflare.com/__down?bytes=25000000")]
    [InlineData("https://example.com/down?foo=1", 100, "https://example.com/down?foo=1&bytes=100")]
    [InlineData("https://example.com/down", 0, "https://example.com/down?bytes=1")] // clamped to >= 1
    public void BuildDownloadUri_AppendsBytesParameter(string baseUrl, long bytes, string expected)
    {
        Assert.Equal(expected, SpeedTestService.BuildDownloadUri(baseUrl, bytes).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/file")]
    public void BuildDownloadUri_InvalidBase_Throws(string baseUrl)
    {
        Assert.Throws<ArgumentException>(() => SpeedTestService.BuildDownloadUri(baseUrl, 100));
    }
}

public sealed class SpeedTestServiceTests
{
    /// <summary>Stub handler: GET returns the requested byte count, POST succeeds; can be told to fail one leg.</summary>
    private sealed class StubHandler(bool failDownload = false, bool failUpload = false) : HttpMessageHandler
    {
        public int GetCount;
        public int PostCount;
        public long LastUploadBytes;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Yield();
            if (request.Method == HttpMethod.Post)
            {
                Interlocked.Increment(ref PostCount);
                LastUploadBytes = request.Content is null ? 0 : (await request.Content.ReadAsByteArrayAsync(ct)).LongLength;
                return new HttpResponseMessage(failUpload ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
            }

            Interlocked.Increment(ref GetCount);
            if (failDownload)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new ByteArrayContent([]) };

            var query = request.RequestUri?.Query ?? "";
            var bytes = 0L;
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length == 2 && kv[0] == "bytes")
                    bytes = long.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            var payload = new byte[Math.Min(bytes, 1_000_000)];
            Array.Fill(payload, (byte)0x5A);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        }
    }

    private static SpeedTestSettings Settings() => new()
    {
        DownloadUrl = "https://speed.example.test/__down",
        UploadUrl = "https://speed.example.test/__up",
        DownloadBytes = 100_000
    };

    [Fact]
    public async Task MeasureAsync_AllLegsSucceed_ReportsSpeedsAndRecordsHistory()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler);
        var svc = new SpeedTestService(http);

        var result = await svc.MeasureAsync(Settings());

        Assert.Null(result.Error);
        Assert.True(result.DownloadMbps > 0, "download should be positive against the stub");
        Assert.True(result.UploadMbps > 0, "upload should be positive against the stub");
        Assert.True(result.LatencyMs > 0, "latency should be positive against the stub");
        Assert.Equal("https://speed.example.test/__down", result.ServerUrl);
        Assert.Equal(3 + 1, handler.GetCount); // 3 latency probes + 1 download
        Assert.Equal(1, handler.PostCount);
        Assert.True(handler.LastUploadBytes > 0);
        Assert.Single(svc.History);
        Assert.Equal(result, svc.History[0]);
    }

    [Fact]
    public async Task MeasureAsync_UploadFails_ZeroesUploadLegOnly()
    {
        var handler = new StubHandler(failUpload: true);
        using var http = new HttpClient(handler);
        var svc = new SpeedTestService(http);

        var result = await svc.MeasureAsync(Settings());

        Assert.Equal(0, result.UploadMbps);
        Assert.True(result.DownloadMbps > 0);
        Assert.NotNull(result.Error);
        Assert.Contains("Upload", result.Error);
    }

    [Fact]
    public async Task MeasureAsync_DownloadFails_ZeroesDownloadLegAndLatency()
    {
        var handler = new StubHandler(failDownload: true);
        using var http = new HttpClient(handler);
        var svc = new SpeedTestService(http);

        var result = await svc.MeasureAsync(Settings());

        Assert.Equal(0, result.DownloadMbps);
        Assert.Equal(0, result.LatencyMs); // latency probes hit the same failing endpoint
        Assert.True(result.UploadMbps > 0);
        Assert.NotNull(result.Error);
        Assert.Contains("Download", result.Error);
    }

    [Fact]
    public void History_AddCapsAt500AndStaysNewestFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "history.json");
        try
        {
            var svc = new SpeedTestService(new HttpClient(new StubHandler()), path);
            var baseTime = DateTimeOffset.UtcNow;
            for (var i = 0; i < SpeedTestService.MaxHistoryEntries + 5; i++)
                svc.Add(new SpeedTestResult(baseTime.AddMinutes(i), i, i, 10, "https://x.test", null));

            Assert.Equal(SpeedTestService.MaxHistoryEntries, svc.History.Count);
            Assert.Equal(500, svc.History.Count);
            // Newest first: the last added entry (index 504) is at the head.
            Assert.Equal(baseTime.AddMinutes(504), svc.History[0].TimestampUtc);
            Assert.Equal(baseTime.AddMinutes(5), svc.History[^1].TimestampUtc);

            // A fresh service over the same file loads the same capped history.
            var reloaded = new SpeedTestService(new HttpClient(new StubHandler()), path);
            Assert.Equal(500, reloaded.History.Count);
            Assert.Equal(baseTime.AddMinutes(504), reloaded.History[0].TimestampUtc);
            Assert.Equal(reloaded.History, reloaded.Load());
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void History_InMemoryOnly_AddAndLoad()
    {
        var svc = new SpeedTestService(new HttpClient(new StubHandler()));
        Assert.Empty(svc.History);
        var entry = new SpeedTestResult(DateTimeOffset.UtcNow, 100, 50, 12, "https://x.test", null);
        svc.Add(entry);
        Assert.Single(svc.History);
        Assert.Equal(entry, svc.Load()[0]);
    }
}
