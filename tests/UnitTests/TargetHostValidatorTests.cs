using System.Text.Json;
using NetworkDiagnostic.Core.Options;
using Xunit;

namespace UnitTests;

/// <summary>v2.7.0 Phase 0.2: monitor-target host validation and the
/// settings-model build / round-trip workflow.</summary>
public sealed class TargetHostValidatorTests
{
    [Theory]
    [InlineData("example.com")]
    [InlineData("cloudflare.com")]
    [InlineData("my-host.local")]
    [InlineData("localhost")]
    [InlineData("router")]
    [InlineData("sub.domain.example.org")]
    public void Validate_AcceptsHostnames(string host) =>
        Assert.True(TargetHostValidator.Validate(host).IsValid, host);

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("192.168.1.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("fe80::1")]
    public void Validate_AcceptsIpAddresses(string host) =>
        Assert.True(TargetHostValidator.Validate(host).IsValid, host);

    [Theory]
    [InlineData("", TargetHostValidationReason.Empty)]
    [InlineData("   ", TargetHostValidationReason.Empty)]
    [InlineData(null, TargetHostValidationReason.Empty)]
    [InlineData("not a host", TargetHostValidationReason.InvalidCharacters)]
    [InlineData("https://example.com", TargetHostValidationReason.InvalidCharacters)]
    [InlineData("exam ple.com", TargetHostValidationReason.InvalidCharacters)]
    [InlineData("bad_host!.com", TargetHostValidationReason.InvalidCharacters)]
    [InlineData("999.999.999.999", TargetHostValidationReason.InvalidIpAddress)]
    [InlineData("1.2.3.999", TargetHostValidationReason.InvalidIpAddress)]
    [InlineData("2001:::8888", TargetHostValidationReason.InvalidIpAddress)]
    [InlineData("-bad-.com", TargetHostValidationReason.InvalidHostname)]
    public void Validate_RejectsGarbageWithReason(string? host, TargetHostValidationReason reason)
    {
        var result = TargetHostValidator.Validate(host);
        Assert.False(result.IsValid);
        Assert.Equal(reason, result.Reason);
    }

    private static (string, string, string, MonitorTargetKind, string, int, bool) Row(
        string name, string host, MonitorTargetKind kind = MonitorTargetKind.Ping, int port = 0) =>
        (name, host, "", kind, "", port, true);

    [Fact]
    public void Build_KeepsValidRowsAndReportsInvalidInsteadOfDroppingSilently()
    {
        var built = TargetHostValidator.BuildMonitorTargets(
            [Row("dns", "1.1.1.1"), Row("bad", "not a host"), Row("web", "example.com")]);
        Assert.Equal(2, built.Targets.Count);
        Assert.Single(built.Issues);
        Assert.Equal(TargetHostValidationReason.InvalidCharacters, built.Issues[0].Reason);
        Assert.Equal("bad", built.Issues[0].Name);
    }

    [Fact]
    public void Build_DuplicatesKeepFirstAndAreReportedCaseInsensitively()
    {
        var built = TargetHostValidator.BuildMonitorTargets(
            [Row("first", "Example.COM"), Row("second", "example.com"), Row("other-port-kind", "example.com", MonitorTargetKind.TcpPort, 443)]);
        Assert.Equal(2, built.Targets.Count);
        Assert.Equal("first", built.Targets[0].Name);
        Assert.Single(built.Issues);
        Assert.Equal(TargetHostValidationReason.Duplicate, built.Issues[0].Reason);
    }

    [Fact]
    public void Build_TrimsHosts()
    {
        var built = TargetHostValidator.BuildMonitorTargets([Row("x", "  8.8.8.8  ")]);
        Assert.Single(built.Targets);
        Assert.Equal("8.8.8.8", built.Targets[0].Host);
    }

    [Fact]
    public void MonitorTargets_RoundTripThroughAppSettingsJson()
    {
        var built = TargetHostValidator.BuildMonitorTargets(
            [Row("dns", "1.1.1.1"), Row("v6", "2001:4860:4860::8888"), Row("web", "example.com", MonitorTargetKind.Http)]);
        var settings = new AppSettings { MonitorTargets = [.. built.Targets] };
        var json = JsonSerializer.Serialize(settings, AppSettings.JsonOptions);
        var reloaded = JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions)!;
        Assert.Equal(3, reloaded.MonitorTargets.Count);
        Assert.Equal(["1.1.1.1", "2001:4860:4860::8888", "example.com"],
            reloaded.MonitorTargets.Select(t => t.Host));
        Assert.Equal(MonitorTargetKind.Http, reloaded.MonitorTargets[2].Kind);
        // Reloaded targets still validate (persist/reload workflow stays clean).
        Assert.All(reloaded.MonitorTargets, t => Assert.True(TargetHostValidator.IsValid(t.Host)));
    }
}
