using System.Net;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Domain.Models;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

/// <summary>v1.4.0 unit tests: subnet math, version tags, DNS cache, MAC vendor, Wi-Fi survey parsing.</summary>
public sealed class SubnetCalculatorTests
{
    [Theory]
    [InlineData("192.168.1.10/24", "192.168.1.0", "192.168.1.255", "192.168.1.1", "192.168.1.254", 254, "255.255.255.0", "0.0.0.255")]
    [InlineData("10.0.0.0/8", "10.0.0.0", "10.255.255.255", "10.0.0.1", "10.255.255.254", 16777214, "255.0.0.0", "0.255.255.255")]
    [InlineData("192.168.1.10 255.255.255.240", "192.168.1.0", "192.168.1.15", "192.168.1.1", "192.168.1.14", 14, "255.255.255.240", "0.0.0.15")]
    public void TryParse_ComputesCorrectRanges(string input, string network, string broadcast,
        string first, string last, long usable, string mask, string wildcard)
    {
        var ok = SubnetCalculator.TryParse(input, out var info, out var error);
        Assert.True(ok, error);
        Assert.Equal(network, info!.NetworkAddress);
        Assert.Equal(broadcast, info.BroadcastAddress);
        Assert.Equal(first, info.FirstUsableHost);
        Assert.Equal(last, info.LastUsableHost);
        Assert.Equal(usable, info.UsableHosts);
        Assert.Equal(mask, info.SubnetMask);
        Assert.Equal(wildcard, info.WildcardMask);
    }

    [Theory]
    [InlineData("192.168.1.10/24", "Private (192.168.0.0/16)", "C")]
    [InlineData("8.8.8.0/24", "Public", "A")]
    [InlineData("172.16.5.1/12", "Private (172.16.0.0/12)", "B")]
    public void TryParse_ClassifiesScopeAndClass(string input, string scope, string addressClass)
    {
        Assert.True(SubnetCalculator.TryParse(input, out var info, out _));
        Assert.Equal(scope, info!.Scope);
        Assert.StartsWith(addressClass, info.AddressClass);
    }

    [Theory]
    [InlineData("192.168.1.1/33")]
    [InlineData("not-an-ip/24")]
    [InlineData("192.168.1.1 255.0.255.0")] // non-contiguous mask
    [InlineData("")]
    public void TryParse_RejectsInvalidInput(string input)
    {
        Assert.False(SubnetCalculator.TryParse(input, out _, out var error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void TrySplit_ProducesCorrectSubnets()
    {
        var ok = SubnetCalculator.TrySplit("192.168.1.0/24", 26, out var subnets, out var error);
        Assert.True(ok, error);
        Assert.Equal(4, subnets.Count);
        Assert.Equal("192.168.1.0/26", $"{subnets[0].NetworkAddress}/{subnets[0].PrefixLength}");
        Assert.Equal("192.168.1.64/26", $"{subnets[1].NetworkAddress}/{subnets[1].PrefixLength}");
        Assert.Equal("192.168.1.128/26", $"{subnets[2].NetworkAddress}/{subnets[2].PrefixLength}");
        Assert.Equal("192.168.1.192/26", $"{subnets[3].NetworkAddress}/{subnets[3].PrefixLength}");
    }
}

public sealed class VersionTagTests
{
    [Theory]
    [InlineData("v1.4.0", 1, 4, 0)]
    [InlineData("V2.0", 2, 0, 0)]
    [InlineData("1.4.1-beta", 1, 4, 1)]
    [InlineData("releases/v1.10.2", 1, 10, 2)]
    public void TryParse_ExtractsVersionTriple(string tag, int major, int minor, int build)
    {
        Assert.True(VersionTag.TryParse(tag, out var version));
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no numbers here")]
    public void TryParse_ReturnsFalseWithoutNumbers(string? tag)
    {
        Assert.False(VersionTag.TryParse(tag, out _));
    }

    [Fact]
    public void IsNewer_ComparesCorrectly()
    {
        var current = new Version(1, 4, 0);
        Assert.True(VersionTag.IsNewer("v1.4.1", current));
        Assert.True(VersionTag.IsNewer("v2.0.0", current));
        Assert.False(VersionTag.IsNewer("v1.4.0", current));
        Assert.False(VersionTag.IsNewer("v1.3.9", current));
        Assert.False(VersionTag.IsNewer("garbage", current));
    }
}

public sealed class DnsCacheTests
{
    private sealed class FakeDns : IDnsService
    {
        public int Calls;
        public async Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(1, ct);
            return new DnsAnswer(name, recordType, resolver ?? "test", true, 5, ["1.2.3.4"], null, DateTimeOffset.UtcNow);
        }

        public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DnsAnswer>>([]);

        public Task<string?> ReverseLookupAsync(IPAddress address, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task SuccessfulAnswers_AreServedFromCache()
    {
        var dns = new FakeDns();
        var cache = new DnsCache();
        var first = await cache.QueryAsync(dns, "example.com", "A", null, 1000);
        var second = await cache.QueryAsync(dns, "example.com", "A", null, 1000);
        Assert.Equal(1, dns.Calls);
        Assert.Equal(1, cache.Hits);
        Assert.Equal(1, cache.Misses);
        Assert.Equal(first.Answers, second.Answers);
        Assert.Equal(0.1, second.ElapsedMs, 5); // cache-served marker
    }

    [Fact]
    public async Task DifferentNamesOrTypes_DoNotCollide()
    {
        var dns = new FakeDns();
        var cache = new DnsCache();
        await cache.QueryAsync(dns, "example.com", "A", null, 1000);
        await cache.QueryAsync(dns, "example.com", "AAAA", null, 1000);
        await cache.QueryAsync(dns, "other.com", "A", null, 1000);
        await cache.QueryAsync(dns, "example.com", "A", "9.9.9.9", 1000);
        Assert.Equal(4, dns.Calls);
    }

    [Fact]
    public async Task ExpiredEntries_AreQueriedAgain()
    {
        var dns = new FakeDns();
        var cache = new DnsCache(TimeSpan.FromMilliseconds(30));
        await cache.QueryAsync(dns, "example.com", "A", null, 1000);
        await Task.Delay(60);
        Assert.Equal(1, cache.ExpiredEntries);
        await cache.QueryAsync(dns, "example.com", "A", null, 1000);
        Assert.Equal(2, dns.Calls);
    }
}

public sealed class MacVendorServiceTests
{
    [Theory]
    [InlineData("00:1A:11:22:33:44", "00:1A:11:22:33:44")]
    [InlineData("001a11223344", "00:1A:11:22:33:44")]
    [InlineData("00-1A-11-22-33-44", "00:1A:11:22:33:44")]
    public void Normalize_HandlesCommonFormats(string input, string expected)
    {
        Assert.Equal(expected, MacVendorService.Normalize(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("zz:zz:zz:zz:zz:zz")]
    [InlineData("12345")]
    public void Normalize_RejectsInvalidInput(string input)
    {
        Assert.Null(MacVendorService.Normalize(input));
    }

    [Fact]
    public void Lookup_IdentifiesKnownVendors()
    {
        var google = MacVendorService.Lookup("00:1A:11:22:33:44");
        Assert.Equal("Google, Inc.", google.Vendor);
        var vmware = MacVendorService.Lookup("00:0C:29:AA:BB:CC");
        Assert.Equal("VMware, Inc.", vmware.Vendor);
    }

    [Fact]
    public void Lookup_ReportsUnknownGracefully()
    {
        var info = MacVendorService.Lookup("AA:BB:CC:11:22:33");
        Assert.Null(info.Vendor);
        Assert.Contains("Unknown", info.Source);
    }
}

public sealed class WiFiSurveyServiceTests
{
    private const string SampleNetsh = """
Interface name : Wi-Fi
There are 2 networks currently visible.

SSID 1 : HomeNetwork
    Network type            : Infrastructure
    Authentication          : WPA2-Personal
    Encryption              : CCMP
    BSSID 1                 : ac:84:c6:12:34:56
         Signal             : 86%
         Radio type         : 802.11n
         Channel            : 6
    BSSID 2                 : ac:84:c6:12:34:57
         Signal             : 70%
         Radio type         : 802.11n
         Channel            : 11

SSID 2 : OfficeNet
    Network type            : Infrastructure
    Authentication          : WPA3-SAE
    BSSID 1                 : f0:9f:c2:aa:bb:cc
         Signal             : 44%
         Radio type         : 802.11ax
         Channel            : 36
""";

    [Fact]
    public void Parse_ExtractsBssidLevelDetails()
    {
        var networks = new WiFiSurveyService().Parse(SampleNetsh);
        Assert.Equal(3, networks.Count);

        var home1 = networks.First(n => n.Bssid == "ac:84:c6:12:34:56");
        Assert.Equal("HomeNetwork", home1.Ssid);
        Assert.Equal(86, home1.SignalPercent);
        Assert.Equal(6, home1.Channel);
        Assert.Equal("2.4 GHz", home1.Band);
        Assert.Equal("2437 MHz", home1.Frequency);

        var office = networks.First(n => n.Bssid == "f0:9f:c2:aa:bb:cc");
        Assert.Equal("OfficeNet", office.Ssid);
        Assert.Equal(36, office.Channel);
        Assert.Equal("5 GHz", office.Band);
    }
}
