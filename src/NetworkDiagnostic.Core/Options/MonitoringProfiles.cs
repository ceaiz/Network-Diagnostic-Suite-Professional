namespace NetworkDiagnostic.Core.Options;

/// <summary>
/// A named monitoring profile (v1.8.0): an alternative set of probe targets,
/// sampling interval and alert thresholds that can be activated by name
/// (<see cref="AppSettings.ActiveMonitoringProfile"/>) without editing the
/// global values. Every field is optional — anything left unset falls back to
/// the corresponding global setting at resolve time, so a profile can override
/// as little as a single target. Profiles are edited in settings.json; the
/// Settings page selects which one is active.
/// </summary>
public sealed class MonitoringProfile
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Gateway probe target (v1.9.0). Blank means the Monitoring
    /// page's gateway field (or auto-detection) still applies.</summary>
    public string GatewayTarget { get; set; } = string.Empty;
    public string InternetHost { get; set; } = string.Empty;
    public string DnsName { get; set; } = string.Empty;
    public string HttpUrl { get; set; } = string.Empty;
    public int? IntervalSeconds { get; set; }
    public double? LatencyWarningMs { get; set; }
    public double? LossWarningPercent { get; set; }
    public double? JitterWarningMs { get; set; }
}

/// <summary>The effective monitoring configuration after the active profile
/// (if any) has been applied on top of the global settings.</summary>
public sealed record MonitoringConfig(
    string? ProfileName,
    string? GatewayTarget,
    string InternetHost,
    string DnsName,
    string HttpUrl,
    int? IntervalSeconds,
    double LatencyWarningMs,
    double LossWarningPercent,
    double JitterWarningMs)
{
    /// <summary>True when a named profile contributed to this configuration.</summary>
    public bool FromProfile => ProfileName is not null;
}

public static class MonitoringProfiles
{
    /// <summary>Finds a profile by name (trimmed, case-insensitive). A null,
    /// empty or unknown name returns null — callers fall back to globals.</summary>
    public static MonitoringProfile? Find(AppSettings settings, string? name)
    {
        if (settings is null || string.IsNullOrWhiteSpace(name)) return null;
        var wanted = name.Trim();
        foreach (var profile in settings.MonitoringProfiles)
        {
            if (profile is not null && !string.IsNullOrWhiteSpace(profile.Name)
                && string.Equals(profile.Name.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                return profile;
        }
        return null;
    }

    /// <summary>
    /// Resolves the effective monitoring configuration: global settings first,
    /// then every valid field of the active profile on top. Invalid profile
    /// values (blank hosts, out-of-range interval, non-positive thresholds)
    /// are ignored rather than applied, so a hand-edited settings.json can
    /// never push the monitoring loop into a bad state — the engine's own
    /// target normalization remains the final safety net.
    /// </summary>
    public static MonitoringConfig Resolve(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var profile = Find(settings, settings.ActiveMonitoringProfile);
        if (profile is null)
        {
            return new MonitoringConfig(null, null, settings.InternetProbeHost, settings.DnsProbeHost,
                settings.HttpProbeUrl, null, settings.LatencyWarningMs,
                settings.LossWarningPercent, settings.JitterWarningMs);
        }

        return new MonitoringConfig(
            profile.Name.Trim(),
            NonBlank(profile.GatewayTarget),
            NonBlank(profile.InternetHost) ?? settings.InternetProbeHost,
            NonBlank(profile.DnsName) ?? settings.DnsProbeHost,
            NonBlank(profile.HttpUrl) ?? settings.HttpProbeUrl,
            profile.IntervalSeconds is >= 1 and <= 3600 ? profile.IntervalSeconds : null,
            profile.LatencyWarningMs is > 0 ? profile.LatencyWarningMs.Value : settings.LatencyWarningMs,
            profile.LossWarningPercent is > 0 and <= 100 ? profile.LossWarningPercent.Value : settings.LossWarningPercent,
            profile.JitterWarningMs is > 0 ? profile.JitterWarningMs.Value : settings.JitterWarningMs);
    }

    private static string? NonBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
