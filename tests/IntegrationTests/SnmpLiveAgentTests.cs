using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Network;
using Xunit;

namespace IntegrationTests;

/// <summary>SNMP v3 live-agent test (v2.2.0), env-gated by NDSP_SNMP_TEST_AGENT
/// (format host:port:securityName:authPassword:privPassword; auth SHA-256 /
/// priv AES-128 assumed). When the variable is unset the test returns early —
/// it does NOT fake-pass: the gating/parsing itself is asserted by the
/// companion unit tests (V22SnmpLiveAgentConfigTests in UnitTests), and this
/// test only exercises a real agent when one is provisioned. See core-notes.</summary>
public sealed class SnmpLiveAgentTests
{
    [Fact]
    public async Task V3_agent_poll_succeeds_and_wrong_password_fails()
    {
        var raw = Environment.GetEnvironmentVariable(SnmpLiveAgentConfig.EnvVarName);
        if (!SnmpLiveAgentConfig.TryParse(raw, out var device, out _))
            return; // dormant without a provisioned agent — see class summary

        var service = new SnmpMonitorService(TimeSpan.FromSeconds(5));
        var status = await service.PollAsync(device);
        Assert.True(status.Reachable, status.Error);
        Assert.False(string.IsNullOrWhiteSpace(status.SysName) && status.Uptime is null,
            "Expected a sysName or sysUpTime response from the live agent.");
        Assert.True(status.SysName is not null || status.Uptime is not null);
        // v2.4.0: when the external agent serves ifXTable, the 64-bit counters
        // must be the authoritative ones (presence itself is agent-dependent,
        // so this only asserts the invariant for rows that carry them).
        foreach (var iface in status.Interfaces)
        {
            if (iface.InOctets64 is { } hcIn) Assert.Equal(hcIn, iface.EffectiveInOctets);
            if (iface.OutOctets64 is { } hcOut) Assert.Equal(hcOut, iface.EffectiveOutOctets);
        }

        var wrong = new SnmpDevice
        {
            Name = device.Name, Host = device.Host, Port = device.Port,
            Version = SnmpProtocolVersion.V3, SecurityName = device.SecurityName,
            AuthProtocol = SnmpAuthProtocol.Sha256, AuthPassword = device.AuthPassword + "-wrong",
            PrivProtocol = SnmpPrivProtocol.Aes128, PrivPassword = device.PrivPassword
        };
        var bad = await service.PollAsync(wrong);
        Assert.False(bad.Reachable);
    }
}
