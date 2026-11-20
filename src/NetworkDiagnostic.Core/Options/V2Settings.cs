namespace NetworkDiagnostic.Core.Options;

/// <summary>How the generic webhook channel (v2.0.0) shapes its JSON payload.</summary>
public enum WebhookFormat
{
    /// <summary>Plain JSON object: { text, title, severity, timestamp } — accepted by most endpoints.</summary>
    Generic,
    /// <summary>Discord webhook shape: { content }.</summary>
    Discord,
    /// <summary>Slack incoming-webhook shape: { text }.</summary>
    Slack
}

/// <summary>Probe kind for a multi-target monitoring entry (v2.0.0).
/// <see cref="TcpPort"/> was added in v2.1.0.</summary>
public enum MonitorTargetKind
{
    Ping,
    Http,
    /// <summary>TCP connect check against <see cref="MonitorTarget.Port"/> (v2.1.0).</summary>
    TcpPort
}

/// <summary>One host watched by the multi-target live monitor (v2.0.0).
/// Targets sharing a <see cref="Group"/> name are displayed together and can be
/// alert-muted as a group via <see cref="AppSettings.MutedTargetGroups"/>.</summary>
public sealed class MonitorTarget
{
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public MonitorTargetKind Kind { get; set; } = MonitorTargetKind.Ping;
    /// <summary>Only used when <see cref="Kind"/> is Http; empty means https:// + Host.</summary>
    public string HttpUrl { get; set; } = string.Empty;
    /// <summary>Only used when <see cref="Kind"/> is TcpPort (v2.1.0); values outside
    /// 1–65535 make the probe report the target Down with a configuration error.</summary>
    public int Port { get; set; } = 0;
    public bool AlertsEnabled { get; set; } = true;
}

/// <summary>LAN discovery settings (v2.0.0). The known-device baseline itself is
/// stored by the discovery service next to the database, not in settings.json.</summary>
public sealed class DiscoverySettings
{
    /// <summary>Raise a network event when a scan finds a device that is not in the baseline.</summary>
    public bool AlertOnNewDevice { get; set; } = true;
    /// <summary>Optional CIDR override (e.g. "192.168.1.0/24"). Empty = the primary local subnet.</summary>
    public string SubnetOverride { get; set; } = string.Empty;
    /// <summary>Per-host probe timeout for the sweep, milliseconds (clamped 50–5000 by the service).</summary>
    public int ScanTimeoutMs { get; set; } = 400;
    /// <summary>Interval between automatic device-watch scans (v2.2.0), seconds (clamped 60–86400).</summary>
    public int WatchIntervalSeconds { get; set; } = 300;
}

/// <summary>Built-in speed test settings (v2.0.0). Defaults target Cloudflare's
/// public speed-test endpoints; both URLs are user-replaceable (e.g. a self-hosted
/// LibreSpeed instance). Scheduling reuses the app's scheduled-run infrastructure:
/// when <see cref="ScheduledEnabled"/> is set, a speed test runs every
/// <see cref="ScheduledIntervalHours"/> hours alongside scheduled diagnostics.</summary>
public sealed class SpeedTestSettings
{
    public string DownloadUrl { get; set; } = "https://speed.cloudflare.com/__down";
    public string UploadUrl { get; set; } = "https://speed.cloudflare.com/__up";
    /// <summary>Bytes requested per download measurement (clamped 1–200 MB by the service).</summary>
    public int DownloadBytes { get; set; } = 25_000_000;
    public bool ScheduledEnabled { get; set; } = false;
    public int ScheduledIntervalHours { get; set; } = 0;
    /// <summary>ISP quality-drop alerts (v2.2.0): after each scheduled speed test,
    /// compare the result with the median of the previous successful runs and
    /// raise an alert when download or upload drops by more than
    /// <see cref="BaselineDropThresholdPercent"/> percent.</summary>
    public bool BaselineAlertEnabled { get; set; } = false;
    /// <summary>How many previous successful runs form the baseline median (clamped 2–50).</summary>
    public int BaselineSampleCount { get; set; } = 5;
    /// <summary>Drop percentage that counts as a material quality drop (clamped 5–90).</summary>
    public double BaselineDropThresholdPercent { get; set; } = 30;
}

/// <summary>SNMP protocol version for a polled device. v3 support was added in v2.1.0.</summary>
public enum SnmpProtocolVersion
{
    V2c = 2,
    V3 = 3
}

/// <summary>SNMP v3 authentication protocol (v2.1.0).</summary>
public enum SnmpAuthProtocol
{
    None,
    Md5,
    Sha1,
    Sha256
}

/// <summary>SNMP v3 privacy (encryption) protocol (v2.1.0).</summary>
public enum SnmpPrivProtocol
{
    None,
    Des,
    Aes128
}

/// <summary>One SNMP-polled device (router/switch, v2.0.0). The community string is a
/// credential: it is DPAPI-protected at rest by the settings service, like the
/// Telegram bot token. SNMP v3 (auth/privacy) was added in v2.1.0; the v3 passwords
/// get the same DPAPI protection as the community string.</summary>
public sealed class SnmpDevice
{
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 161;
    public string Community { get; set; } = "public";

    // ---- v2.1.0: SNMP v3 (USM). Ignored unless Version is V3. ----
    public SnmpProtocolVersion Version { get; set; } = SnmpProtocolVersion.V2c;
    /// <summary>v3 security name (user name).</summary>
    public string SecurityName { get; set; } = string.Empty;
    public SnmpAuthProtocol AuthProtocol { get; set; } = SnmpAuthProtocol.None;
    /// <summary>v3 authentication password (credential, DPAPI-protected at rest).</summary>
    public string AuthPassword { get; set; } = string.Empty;
    public SnmpPrivProtocol PrivProtocol { get; set; } = SnmpPrivProtocol.None;
    /// <summary>v3 privacy password (credential, DPAPI-protected at rest).</summary>
    public string PrivPassword { get; set; } = string.Empty;
}

/// <summary>User plugin tools (v2.0.0): scripts declared by JSON manifests in a folder.
/// Plugins are opt-in twice over — this master switch AND each manifest's own
/// "enabled" flag must both be on before anything executes.</summary>
public sealed class PluginSettings
{
    public bool Enabled { get; set; } = false;
    /// <summary>Folder holding plugin manifests; relative paths resolve under the app data directory.</summary>
    public string Folder { get; set; } = "plugins";
}
