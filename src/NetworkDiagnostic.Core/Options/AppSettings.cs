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
    public bool EnableDemoData { get; set; }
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

    /// <summary>Low-resource mode (v2.7.0, Phase 2): reduces UI refresh work
    /// on low-end machines. EXACT behaviour (implemented via
    /// <see cref="LowResourcePolicy"/> at the consumption points):
    /// (a) the Live Monitoring chart re-render timer runs at 3× its normal
    /// 500 ms interval (1500 ms); (b) the Traffic Inspector packet-list timer
    /// runs at 3× 500 ms (1500 ms) and its chart/aggregation timer at 3× 1 s
    /// (3 s). What NEVER changes: monitoring probe intervals, packet capture
    /// itself, the capture ring-buffer capacity and its drop policy — no data
    /// is discarded or sampled away; only how often the UI repaints slows.
    /// Applied live on settings save (the consumers subscribe to
    /// ISettingsService.SettingsChanged). Off by default.</summary>
    public bool LowResourceMode { get; set; }

    // Monitoring probe targets (defaults match the values hard-coded before v1.5.0).
    public string InternetProbeHost { get; set; } = "1.1.1.1";
    public string DnsProbeHost { get; set; } = "cloudflare.com";
    public string HttpProbeUrl { get; set; } = "https://www.cloudflare.com";

    // Monitoring profiles (v1.8.0): named overrides for the probe targets,
    // interval and alert thresholds above. Empty list / empty active name
    // means the global values are used exactly as before.
    public List<MonitoringProfile> MonitoringProfiles { get; set; } = [];
    public string ActiveMonitoringProfile { get; set; } = string.Empty;

    // Settings profiles (v2.7.0, Phase 2 §2.5): named snapshots of the
    // ENTIRE settings object (see SettingsProfile) — unlike the monitoring
    // profiles above, which only override probe targets/thresholds. Stored
    // inside AppSettings so they persist in the same settings.json through
    // the same ISettingsService save path. Empty active name = the built-in
    // "Default" (the live values are not a stored snapshot).
    public List<SettingsProfile> SettingsProfiles { get; set; } = [];
    public string ActiveSettingsProfileName { get; set; } = string.Empty;
    public double WeightLatency { get; set; } = 0.24;
    public double WeightPacketLoss { get; set; } = 0.24;
    public double WeightJitter { get; set; } = 0.14;
    public double WeightStability { get; set; } = 0.12;
    public double WeightDns { get; set; } = 0.12;
    public double WeightConnectivity { get; set; } = 0.14;
    public int MaxChartPoints { get; set; } = 5000;

    /// <summary>v2.6.0 (Phase 3, item 11): per-panel Live Monitoring chart
    /// kind, keyed by panel name ("Latency", "Loss", "Jitter", "Dns", "Http",
    /// "Gauge"). Values are ChartKind names (Line/Area/Bar/StepLine/Gauge);
    /// missing/invalid entries fall back to Line. Stored as strings so Core
    /// does not depend on the Visualization project.</summary>
    public Dictionary<string, string> MonitoringChartKinds { get; set; } = [];

    /// <summary>v2.9.0 (Part A): Live Monitoring chart panel size preset
    /// ("Compact" / "Comfortable" / "Large") chosen on the Monitoring
    /// page's chart toolbar.</summary>
    public string MonitoringChartPreset { get; set; } = "Comfortable";

    /// <summary>v2.9.0 (Part A): the targets grid's persisted sort, as
    /// "SortMemberPath|Ascending" or "SortMemberPath|Descending"; null =
    /// the grid's natural (insertion) order.</summary>
    public string? MonitoringTargetsSort { get; set; }

    /// <summary>v2.9.0 (Part A): the anomalies grid's persisted sort,
    /// same encoding as <see cref="MonitoringTargetsSort"/>.</summary>
    public string? MonitoringAnomaliesSort { get; set; }

    /// <summary>v2.9.0 (Part A): multi-target overlay series order —
    /// "Name", "Latency" (latest value, descending) or "Status"
    /// (Down first, then Warning, Ok, Unknown).</summary>
    public string MonitoringOverlaySort { get; set; } = "Name";

    /// <summary>v2.9.0 (Part A): the Monitoring events list order —
    /// true = newest first (the historical default), false = oldest
    /// first.</summary>
    public bool MonitoringEventsNewestFirst { get; set; } = true;

    /// <summary>When the weekly smart summary was last generated
    /// (v2.9.0, Part B item 9); null = never. The app regenerates in the
    /// background when the stamp is older than the summary window.</summary>
    public DateTimeOffset? LastSmartSummaryUtc { get; set; }

    /// <summary>Minutes between repeated "still ongoing" alert reminders for a
    /// sustained threshold breach (v1.9.0). 0 = off (alerts fire on crossing
    /// only, as before). Values outside 1-1440 are treated as off.</summary>
    public int AlertRepeatMinutes { get; set; }

    /// <summary>Maintenance windows (v1.9.0) during which monitoring alerts are
    /// suppressed. Empty = no suppression.</summary>
    public List<MaintenanceWindow> MaintenanceWindows { get; set; } = [];

    /// <summary>Automatic history retention (v1.9.0): at startup, sessions older
    /// than this many days are purged. 0 = keep everything (manual purge only).</summary>
    public int HistoryRetentionDays { get; set; }

    /// <summary>Scheduled diagnostic runs (v1.8.0). Off by default; see
    /// <see cref="SchedulingSettings"/>.</summary>
    public SchedulingSettings Scheduling { get; set; } = new();

    /// <summary>Weekly uptime report (v1.9.0). Off by default; see
    /// <see cref="WeeklyReportSettings"/>.</summary>
    public WeeklyReportSettings WeeklyReport { get; set; } = new();

    // ---- v2.0.0 additions. Every block defaults to off/empty so a pre-2.0
    // settings file deserializes to exactly the old behaviour. ----

    /// <summary>Multi-target live monitoring: watch many hosts at once (grid view,
    /// groups, per-group alert muting). See <see cref="MonitorTarget"/>.</summary>
    public bool MultiTargetEnabled { get; set; }
    public int MultiTargetIntervalSeconds { get; set; } = 15;

    /// <summary>v2.9.0 (Part 0, item 1): the pipeline watchdog's stall
    /// window, in seconds. When a running live pipeline (capture,
    /// monitoring, multi-target) produces nothing for this long, the
    /// watchdog restarts it, logs the event and records it on the System
    /// Status page instead of the section dying silently. Clamped to
    /// 1..600 at the watchdog; for the sample-based pipelines the
    /// effective window is additionally floored at twice the probe
    /// interval plus the probe budget, so a slow-but-healthy cadence
    /// never trips it.</summary>
    public int PipelineStallWindowSeconds { get; set; } = 15;
    public List<MonitorTarget> MonitorTargets { get; set; } = [];
    public List<string> MutedTargetGroups { get; set; } = [];

    /// <summary>LAN discovery (subnet scan, new-device baseline alerts).</summary>
    public DiscoverySettings Discovery { get; set; } = new();

    /// <summary>Built-in internet speed test.</summary>
    public SpeedTestSettings SpeedTest { get; set; } = new();

    /// <summary>SNMP-polled devices and their poll interval (seconds, clamped 5–3600).</summary>
    public List<SnmpDevice> SnmpDevices { get; set; } = [];
    public int SnmpPollSeconds { get; set; } = 30;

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
    public bool DashboardAllowLan { get; set; }

    /// <summary>Floating mini widget (v2.1.0): a small always-on-top window with
    /// the current ping/status, shown at startup when true.</summary>
    public bool FloatingWidgetEnabled { get; set; }

    // ---- v2.2.0 additions. Defaults preserve pre-2.2 behaviour. ----

    /// <summary>Web dashboard HTTPS (v2.2.0): when true the dashboard binds an
    /// https:// prefix using the app's self-signed certificate (generated and
    /// persisted under the app data directory). On Windows the prefix also
    /// needs a one-time http.sys certificate binding (netsh) — see
    /// docs/LIMITATIONS.md. Off by default; HTTP behaviour is unchanged.</summary>
    public bool DashboardUseHttps { get; set; }

    /// <summary>Periodic new-device watching (v2.2.0): when true the app (and the
    /// headless service host) re-runs LAN discovery on the discovery watch
    /// interval and alerts on first-seen / departed devices against the
    /// persisted baseline. Off by default.</summary>
    public bool DeviceWatchEnabled { get; set; }

    /// <summary>Alert notification settings (local surfaces: desktop
    /// notifications and the alert sound).
    /// Everything outbound is off by default. A settings file written
    /// before v1.7.0 has no "Notifications" section and deserializes to these defaults;
    /// an explicit null in the file is treated as defaults by readers (the
    /// notification service and SettingsViewModel both null-guard it).
    /// Migration: settings files written by older versions may still
    /// contain fields for channels and features removed in v2.6.0 / v2.8.0.
    /// System.Text.Json ignores unknown properties by default (JsonOptions does
    /// not enable unmapped-member errors), so those values are dropped on load
    /// and never written back on the next save — loading cannot crash and no
    /// saved value can point at a removed channel.</summary>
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

/// <summary>Alert notification settings. Since v2.8.0 there are no outbound
/// notification channels left: the remaining alert surfaces are local only
/// (in-app alerts, desktop notifications and the alert sound). Old settings
/// files that still carry fields for removed outbound channels load fine
/// (unknown JSON properties are ignored by <see cref="AppSettings.JsonOptions"/>)
/// and those fields are gone after the next save.</summary>
public sealed class NotificationSettings
{
    /// <summary>Master switch for alert notifications (test messages ignore this
    /// switch — they are an explicit user action).</summary>
    public bool Enabled { get; set; }

    /// <summary>Play the Windows exclamation sound when a monitoring alert is
    /// raised (v1.9.0). A local surface with its own toggle.</summary>
    public bool SoundOnAlert { get; set; }

    /// <summary>Show a Windows desktop (tray balloon) notification for
    /// important alerts — Warning and Critical (v2.6.0, Phase 3 item 5).
    /// ON by default, consistent with the other local alert surface
    /// (in-app toasts are always on); it is a local surface, so it is not
    /// gated by the master <see cref="Enabled"/> switch. Only the GUI host
    /// shows it — the Windows Service host runs in session 0 and never
    /// displays it.</summary>
    public bool DesktopNotificationsEnabled { get; set; } = true;
}
