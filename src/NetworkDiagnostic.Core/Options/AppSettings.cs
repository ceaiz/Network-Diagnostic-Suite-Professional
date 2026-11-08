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
    public List<string> DnsResolvers { get; set; } = ["System", "1.1.1.1", "8.8.8.8", "9.9.9.9"];
    public double LatencyWarningMs { get; set; } = 150;
    public double LatencyCriticalMs { get; set; } = 400;
    public double LossWarningPercent { get; set; } = 2;
    public double LossCriticalPercent { get; set; } = 10;
    public double JitterWarningMs { get; set; } = 30;
    public int CertExpiryWarningDays { get; set; } = 14;
    public bool EnableDemoData { get; set; } = false;
    public string ReportDirectory { get; set; } = "reports";
    public double WeightLatency { get; set; } = 0.24;
    public double WeightPacketLoss { get; set; } = 0.24;
    public double WeightJitter { get; set; } = 0.14;
    public double WeightStability { get; set; } = 0.12;
    public double WeightDns { get; set; } = 0.12;
    public double WeightConnectivity { get; set; } = 0.14;
    public int MaxChartPoints { get; set; } = 5000;

    // --- v1.3.0: tray, background monitoring, dashboard, updates, caching ---
    /// <summary>Show the notification-area icon.</summary>
    public bool ShowTrayIcon { get; set; } = true;
    /// <summary>Closing the main window hides it to the tray instead of exiting.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Keep monitoring (and alerts) running while the window is hidden.</summary>
    public bool BackgroundMonitoring { get; set; } = true;
    /// <summary>Notify (tray balloon) when the measured quality score drops sharply.</summary>
    public bool NotifyOnQualityDrop { get; set; } = true;
    /// <summary>Run the local web dashboard (http://localhost:port).</summary>
    public bool WebDashboardEnabled { get; set; } = false;
    public int WebDashboardPort { get; set; } = 5050;
    /// <summary>Owner/name of the GitHub repository used for update checks; empty = built-in default.</summary>
    public string UpdateRepository { get; set; } = "";
    /// <summary>Cache successful DNS answers for a few minutes to speed up repeated lookups.</summary>
    public bool DnsCacheEnabled { get; set; } = true;
    /// <summary>Run independent diagnostic stages in parallel instead of sequentially.</summary>
    public bool ParallelDiagnostics { get; set; } = true;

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
