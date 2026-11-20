using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.Network;

/// <summary>Parser for the NDSP_SNMP_TEST_AGENT environment variable used by
/// the env-gated SNMP v3 live-agent integration test (v2.2.0).
/// Format: host:port:securityName:authPassword:privPassword
/// (auth SHA-256 / priv AES-128 are assumed; passwords may contain ':' —
/// only the first four separators are split).</summary>
public static class SnmpLiveAgentConfig
{
    public const string EnvVarName = "NDSP_SNMP_TEST_AGENT";

    public static bool TryParse(string? value, out SnmpDevice device, out string error)
    {
        device = new SnmpDevice();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"{EnvVarName} is not set.";
            return false;
        }
        var parts = value.Split(':', 5);
        if (parts.Length != 5)
        {
            error = $"{EnvVarName} must have the format host:port:securityName:authPassword:privPassword.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(parts[0]) || !int.TryParse(parts[1], out var port) || port is < 1 or > 65535)
        {
            error = $"{EnvVarName} has an invalid host or port.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(parts[2]) || string.IsNullOrEmpty(parts[3]) || string.IsNullOrEmpty(parts[4]))
        {
            error = $"{EnvVarName} has an empty security name or password.";
            return false;
        }
        device = new SnmpDevice
        {
            Name = "live-agent-test",
            Host = parts[0].Trim(),
            Port = port,
            Version = SnmpProtocolVersion.V3,
            SecurityName = parts[2],
            AuthProtocol = SnmpAuthProtocol.Sha256,
            AuthPassword = parts[3],
            PrivProtocol = SnmpPrivProtocol.Aes128,
            PrivPassword = parts[4]
        };
        return true;
    }
}
