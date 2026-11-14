using NetworkDiagnostic.Core.Options;
using Xunit;

namespace UnitTests;

/// <summary>v1.8.0 monitoring profiles: resolution of the active profile over
/// the global settings, with invalid profile values ignored.</summary>
public sealed class MonitoringProfilesTests
{
    private static AppSettings Globals() => new()
    {
        InternetProbeHost = "1.1.1.1",
        DnsProbeHost = "cloudflare.com",
        HttpProbeUrl = "https://www.cloudflare.com",
        LatencyWarningMs = 150,
        LossWarningPercent = 2,
        JitterWarningMs = 30
    };

    [Fact]
    public void No_profiles_resolves_to_globals()
    {
        var config = MonitoringProfiles.Resolve(Globals());
        Assert.False(config.FromProfile);
        Assert.Null(config.ProfileName);
        Assert.Null(config.IntervalSeconds);
        Assert.Equal("1.1.1.1", config.InternetHost);
        Assert.Equal(150, config.LatencyWarningMs);
    }

    [Fact]
    public void Active_profile_overrides_only_what_it_sets()
    {
        var s = Globals();
        s.MonitoringProfiles.Add(new MonitoringProfile
        {
            Name = "Gaming",
            InternetHost = "8.8.8.8",
            IntervalSeconds = 2,
            LatencyWarningMs = 80
        });
        s.ActiveMonitoringProfile = "Gaming";

        var config = MonitoringProfiles.Resolve(s);
        Assert.True(config.FromProfile);
        Assert.Equal("Gaming", config.ProfileName);
        Assert.Equal("8.8.8.8", config.InternetHost);
        Assert.Equal("cloudflare.com", config.DnsName);       // untouched -> global
        Assert.Equal("https://www.cloudflare.com", config.HttpUrl);
        Assert.Equal(2, config.IntervalSeconds);
        Assert.Equal(80, config.LatencyWarningMs);
        Assert.Equal(2, config.LossWarningPercent);           // untouched -> global
        Assert.Equal(30, config.JitterWarningMs);
    }

    [Fact]
    public void Profile_lookup_is_case_insensitive_and_trims()
    {
        var s = Globals();
        s.MonitoringProfiles.Add(new MonitoringProfile { Name = "Office" });
        s.ActiveMonitoringProfile = "  office ";
        var config = MonitoringProfiles.Resolve(s);
        Assert.True(config.FromProfile);
        Assert.Equal("Office", config.ProfileName);
    }

    [Fact]
    public void Unknown_active_profile_falls_back_to_globals()
    {
        var s = Globals();
        s.MonitoringProfiles.Add(new MonitoringProfile { Name = "Office", InternetHost = "9.9.9.9" });
        s.ActiveMonitoringProfile = "DoesNotExist";
        var config = MonitoringProfiles.Resolve(s);
        Assert.False(config.FromProfile);
        Assert.Equal("1.1.1.1", config.InternetHost);
    }

    [Fact]
    public void Invalid_profile_values_are_ignored()
    {
        var s = Globals();
        s.MonitoringProfiles.Add(new MonitoringProfile
        {
            Name = "Broken",
            InternetHost = "   ",
            IntervalSeconds = 99999,
            LatencyWarningMs = -5,
            LossWarningPercent = 150,
            JitterWarningMs = 0
        });
        s.ActiveMonitoringProfile = "Broken";

        var config = MonitoringProfiles.Resolve(s);
        Assert.True(config.FromProfile);
        Assert.Equal("1.1.1.1", config.InternetHost);
        Assert.Null(config.IntervalSeconds);
        Assert.Equal(150, config.LatencyWarningMs);
        Assert.Equal(2, config.LossWarningPercent);
        Assert.Equal(30, config.JitterWarningMs);
    }

    [Fact]
    public void Resolve_includes_profile_gateway_target()
    {
        var s = Globals();
        s.MonitoringProfiles.Add(new MonitoringProfile { Name = "Office", GatewayTarget = " 192.168.1.1 " });
        s.ActiveMonitoringProfile = "Office";

        var config = MonitoringProfiles.Resolve(s);
        Assert.Equal("192.168.1.1", config.GatewayTarget);
    }

    [Fact]
    public void Resolve_gateway_is_null_without_a_profile_gateway()
    {
        var s = Globals();
        Assert.Null(MonitoringProfiles.Resolve(s).GatewayTarget);
        s.MonitoringProfiles.Add(new MonitoringProfile { Name = "Office", GatewayTarget = "   " });
        s.ActiveMonitoringProfile = "Office";
        Assert.Null(MonitoringProfiles.Resolve(s).GatewayTarget);
    }

    [Fact]
    public void Find_returns_null_for_blank_or_missing_names()
    {
        var s = Globals();
        s.MonitoringProfiles.Add(new MonitoringProfile { Name = "Office" });
        Assert.Null(MonitoringProfiles.Find(s, null));
        Assert.Null(MonitoringProfiles.Find(s, ""));
        Assert.Null(MonitoringProfiles.Find(s, "nope"));
        Assert.NotNull(MonitoringProfiles.Find(s, "Office"));
    }
}
