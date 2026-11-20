using System.Text.Json;
using System.Text.Json.Serialization;
using NetworkDiagnostic.Core.Abstractions;

namespace NetworkDiagnostic.Core.Options;

public sealed class AppSettings
{
    [JsonIgnore]
    public const string FileName = "settings.json";

    public string Theme { get; set; } = "Dark";
    public int PingCount { get; set; } = 4;
    public int PingTimeoutMs { get; set; } = 1500;
    public int PingIntervalMs { get; set; } = 80;
    public int TraceMaxHops { get; set; } = 20;
    public int DnsTimeoutMs { get; set; } = 2500;
    public int HttpTimeoutMs { get; set; } = 8000;
    public int MonitorIntervalSeconds { get; set; } = 5;
    public int BandwidthMb { get; set; } = 10;
    // DNS benchmark comparison set. v2.1.0 adds the Iranian providers Shecan
    // (178.22.122.100) and Electro (78.157.42.100) to the defaults — see
    // Network.KnownDnsResolvers for the full named catalog. Existing settings
    // files keep whatever list they already have.
    public List<string> DnsResolvers { get; set; } = ["System", "1.1.1.1", "8.8.8.8", "9.9.9.9", "178.22.122.100", "78.157.42.100"];
    public double LatencyWarningMs { get; set; } = 150;
    public double LatencyCriticalMs { get; set; } = 400;
    public double LossWarningPercent { get; set; } = 2;
    public double LossCriticalPercent { get; set; } = 10;
    public double JitterWarningMs { get; set; } = 30;
    public int CertExpiryWarningDays { get; set; } = 14;
    public bool EnableDemoData { get; set; } = false;
    public string ReportDirectory { get; set; } = "reports";
    public bool CloseToTray { get; set; } = true;
    public bool DashboardEnabled { get; set; } = true;
    public int DashboardPort { get; set; } = 8787;
    /// <summary>When true, the local web dashboard requires an access token for /api/* and /events.</summary>
    public bool RequireDashboardToken { get; set; } = true;
    /// <summary>Web dashboard language (v1.8.0): "en" or "fa" (Persian, RTL).
    /// Anything else falls back to English. Applies when the dashboard restarts.</summary>
    public string DashboardLanguage { get; set; } = "en";
    public bool CheckUpdatesOnStart { get; set; } = true;

    // Monitoring probe targets (defaults match the values hard-coded before v1.5.0).
    public string InternetProbeHost { get; set; } = "1.1.1.1";
    public string DnsProbeHost { get; set; } = "cloudflare.com";
    public string HttpProbeUrl { get; set; } = "https://www.cloudflare.com";

    // Monitoring profiles (v1.8.0): named overrides for the probe targets,
    // interval and alert thresholds above. Empty list / empty active name
    // means the global values are used exactly as before.
    public List<MonitoringProfile> MonitoringProfiles { get; set; } = [];
    public string ActiveMonitoringProfile { get; set; } = string.Empty;
    public double WeightLatency { get; set; } = 0.24;
    public double WeightPacketLoss { get; set; } = 0.24;
    public double WeightJitter { get; set; } = 0.14;
    public double WeightStability { get; set; } = 0.12;
    public double WeightDns { get; set; } = 0.12;
    public double WeightConnectivity { get; set; } = 0.14;
    public int MaxChartPoints { get; set; } = 5000;

    /// <summary>Minutes between repeated "still ongoing" alert reminders for a
    /// sustained threshold breach (v1.9.0). 0 = off (alerts fire on crossing
    /// only, as before). Values outside 1-1440 are treated as off.</summary>
    public int AlertRepeatMinutes { get; set; } = 0;

    /// <summary>Maintenance windows (v1.9.0) during which monitoring alerts are
    /// suppressed. Empty = no suppression.</summary>
    public List<MaintenanceWindow> MaintenanceWindows { get; set; } = [];

    /// <summary>Automatic history retention (v1.9.0): at startup, sessions older
    /// than this many days are purged. 0 = keep everything (manual purge only).</summary>
    public int HistoryRetentionDays { get; set; } = 0;

    /// <summary>Scheduled diagnostic runs (v1.8.0). Off by default; see
    /// <see cref="SchedulingSettings"/>.</summary>
    public SchedulingSettings Scheduling { get; set; } = new();

    /// <summary>Weekly uptime report email (v1.9.0). Off by default; see
    /// <see cref="WeeklyReportSettings"/>.</summary>
    public WeeklyReportSettings WeeklyReport { get; set; } = new();

    // ---- v2.0.0 additions. Every block defaults to off/empty so a pre-2.0
    // settings file deserializes to exactly the old behaviour. ----

    /// <summary>Multi-target live monitoring: watch many hosts at once (grid view,
    /// groups, per-group alert muting). See <see cref="MonitorTarget"/>.</summary>
    public bool MultiTargetEnabled { get; set; } = false;
    public int MultiTargetIntervalSeconds { get; set; } = 15;
    public List<MonitorTarget> MonitorTargets { get; set; } = [];
    public List<string> MutedTargetGroups { get; set; } = [];

    /// <summary>LAN discovery (subnet scan, new-device baseline alerts).</summary>
    public DiscoverySettings Discovery { get; set; } = new();

    /// <summary>Built-in internet speed test.</summary>
    public SpeedTestSettings SpeedTest { get; set; } = new();

    /// <summary>SNMP-polled devices and their poll interval (seconds, clamped 5–3600).</summary>
    public List<SnmpDevice> SnmpDevices { get; set; } = [];
    public int SnmpPollSeconds { get; set; } = 30;

    /// <summary>User plugin tools (script manifests in a folder).</summary>
    public PluginSettings Plugins { get; set; } = new();

    /// <summary>Desktop GUI language (v2.0.0): "en" or "fa". Anything else falls back
    /// to English. Independent of <see cref="DashboardLanguage"/> (the web dashboard).</summary>
    public string GuiLanguage { get; set; } = "en";

    /// <summary>Dashboard auto-refresh toggle state (v2.0.0 UI refresh).</summary>
    public bool DashboardAutoRefresh { get; set; } = true;

    /// <summary>Optional GeoIP endpoint template override (v2.0.0), e.g.
    /// "https://ipwho.is/{ip}". Empty = the built-in provider. Lets the traceroute
    /// map use a self-hosted or alternative lookup; failures fall back gracefully.</summary>
    public string GeoIpEndpoint { get; set; } = string.Empty;

    // ---- v2.1.0 additions. Every value defaults to off/empty so a pre-2.1
    // settings file deserializes to exactly the old behaviour. ----

    /// <summary>Web dashboard LAN access (v2.1.0): when true the dashboard also
    /// binds beyond loopback so phones/other machines on the local network can
    /// open it. Off by default; the token check is unchanged, and on Windows
    /// binding a non-loopback prefix can require a URL ACL / firewall allowance —
    /// see docs/LIMITATIONS.md.</summary>
    public bool DashboardAllowLan { get; set; } = false;

    /// <summary>Dashboard widget order (v2.1.0): card keys in the user's chosen
    /// order for the desktop Dashboard page. Empty = built-in order.</summary>
    public List<string> DashboardWidgetOrder { get; set; } = [];

    /// <summary>Two-way Telegram (v2.1.0): when true (and Telegram notifications
    /// are configured) the app polls the bot for a /status command sent from the
    /// configured chat and replies with the current monitoring status.</summary>
    public bool TelegramStatusCommandsEnabled { get; set; } = false;

    /// <summary>Floating mini widget (v2.1.0): a small always-on-top window with
    /// the current ping/status, shown at startup when true.</summary>
    public bool FloatingWidgetEnabled { get; set; } = false;

    /// <summary>Live topology (v2.1.0): while the Topology page's live mode is on,
    /// a full LAN re-discovery runs on this interval (seconds, clamped 30–3600)
    /// in addition to the 5-second per-node ping probes.</summary>
    public int TopologyRediscoverySeconds { get; set; } = 120;

    // ---- v2.2.0 additions. Defaults preserve pre-2.2 behaviour. ----

    /// <summary>Web dashboard HTTPS (v2.2.0): when true the dashboard binds an
    /// https:// prefix using the app's self-signed certificate (generated and
    /// persisted under the app data directory). On Windows the prefix also
    /// needs a one-time http.sys certificate binding (netsh) — see
    /// docs/LIMITATIONS.md. Off by default; HTTP behaviour is unchanged.</summary>
    public bool DashboardUseHttps { get; set; } = false;

    /// <summary>Periodic new-device watching (v2.2.0): when true the app (and the
    /// headless service host) re-runs LAN discovery on the discovery watch
    /// interval and alerts on first-seen / departed devices against the
    /// persisted baseline. Off by default.</summary>
    public bool DeviceWatchEnabled { get; set; } = false;

    /// <summary>Outbound alert notifications (Telegram bot + SMTP email).
    /// Everything is off by default with empty credentials. A settings file written
    /// before v1.7.0 has no "Notifications" section and deserializes to these defaults;
    /// an explicit null in the file is treated as defaults by readers (the
    /// notification service and SettingsViewModel both null-guard it).</summary>
    public NotificationSettings Notifications { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public AppSettingsSnapshot ToSnapshot() => new(
        Theme, PingCount, PingTimeoutMs, PingIntervalMs, TraceMaxHops, DnsTimeoutMs, HttpTimeoutMs,
        MonitorIntervalSeconds, BandwidthMb, [.. DnsResolvers], LatencyWarningMs, LatencyCriticalMs,
        LossWarningPercent, LossCriticalPercent, JitterWarningMs, CertExpiryWarningDays,
        EnableDemoData, ReportDirectory);

    public ScoringWeights ToWeights() => new(WeightLatency, WeightPacketLoss, WeightJitter, WeightStability, WeightDns, WeightConnectivity);
}

/// <summary>Alert notification settings. All channels are off by default and all
/// credentials are empty: enabling a channel without filling in its credentials
/// simply sends nothing. Since v1.8.0 the two credentials (Telegram bot token,
/// SMTP password) are stored DPAPI-protected in settings.json (under
/// %AppData%\NetworkDiagnosticSuiteProfessional) by the settings service —
/// in memory they are always plain, at rest they are not.</summary>
public sealed class NotificationSettings
{
    /// <summary>Master switch for alert notifications (test messages ignore this
    /// switch — they are an explicit user action — but still honour the per-channel switches).</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Play the Windows exclamation sound when a monitoring alert is
    /// raised (v1.9.0). Independent of the outbound channels above.</summary>
    public bool SoundOnAlert { get; set; } = false;

    public bool TelegramEnabled { get; set; } = false;
    public string TelegramBotToken { get; set; } = string.Empty;
    public string TelegramChatId { get; set; } = string.Empty;

    /// <summary>Generic webhook channel (v2.0.0): POSTs a JSON payload to
    /// <see cref="WebhookUrl"/> for every alert. The URL is a credential for
    /// Discord/Slack-style endpoints (it embeds a token), so the settings
    /// service DPAPI-protects it at rest like the bot token.</summary>
    public bool WebhookEnabled { get; set; } = false;
    public string WebhookUrl { get; set; } = string.Empty;
    public WebhookFormat WebhookFormat { get; set; } = WebhookFormat.Generic;

    public bool SmtpEnabled { get; set; } = false;
    public string SmtpHost { get; set; } = string.Empty;
    public int SmtpPort { get; set; } = 587;
    public bool SmtpUseSsl { get; set; } = true;
    public string SmtpUsername { get; set; } = string.Empty;
    public string SmtpPassword { get; set; } = string.Empty;
    public string SmtpFrom { get; set; } = string.Empty;
    public string SmtpTo { get; set; } = string.Empty;

    /// <summary>True when at least one channel is switched on and has its required
    /// fields filled in (master switch ignored — used by the test path).</summary>
    public bool HasUsableChannel =>
        (TelegramEnabled && !string.IsNullOrWhiteSpace(TelegramBotToken) && !string.IsNullOrWhiteSpace(TelegramChatId))
        || (WebhookEnabled && Uri.TryCreate(WebhookUrl, UriKind.Absolute, out var wh)
            && (wh.Scheme == Uri.UriSchemeHttps || wh.Scheme == Uri.UriSchemeHttp))
        || (SmtpEnabled && !string.IsNullOrWhiteSpace(SmtpHost) && SmtpPort is >= 1 and <= 65535
            && !string.IsNullOrWhiteSpace(SmtpFrom) && !string.IsNullOrWhiteSpace(SmtpTo));
}
