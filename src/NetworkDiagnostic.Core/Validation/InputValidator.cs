namespace NetworkDiagnostic.Core.Validation;

public static class InputValidator
{
    public static (bool Valid, string Error) ValidateHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return (false, "A target host is required.");
        var h = host.Trim();
        if (h.Length > 253) return (false, "Host name is too long.");
        if (System.Uri.CheckHostName(h) == UriHostNameType.Unknown) return (false, $"'{h}' is not a valid host name or IP address.");
        return (true, string.Empty);
    }

    public static (bool Valid, string Error) ValidatePort(int port) => port is >= 1 and <= 65535
        ? (true, string.Empty) : (false, "Port must be between 1 and 65535.");

    public static (bool Valid, string Error) ValidateRange(int value, int min, int max, string name) => value >= min && value <= max
        ? (true, string.Empty) : (false, $"{name} must be between {min} and {max}.");

    public static (bool Valid, string Error) ValidateDoubleRange(double value, double min, double max, string name) =>
        !double.IsNaN(value) && value >= min && value <= max
        ? (true, string.Empty) : (false, $"{name} must be between {min} and {max}.");

    public static (bool Valid, string Error) ValidateBandwidthMb(int mb) => mb is >= 1 and <= 100
        ? (true, string.Empty) : (false, "Bandwidth transfer size must be 1-100 MB per direction.");

    public static (bool Valid, string Error) ValidateSettings(Core.Options.AppSettings s)
    {
        var checks = new[]
        {
            ValidateRange(s.PingCount, 1, 1000, "Ping count"),
            ValidateRange(s.PingTimeoutMs, 100, 120000, "Ping timeout"),
            ValidateRange(s.PingIntervalMs, 10, 10000, "Ping interval"),
            ValidateRange(s.TraceMaxHops, 1, 64, "Trace max hops"),
            ValidateRange(s.DnsTimeoutMs, 100, 30000, "DNS timeout"),
            ValidateRange(s.HttpTimeoutMs, 500, 120000, "HTTP timeout"),
            ValidateRange(s.MonitorIntervalSeconds, 1, 3600, "Monitoring interval"),
            ValidateBandwidthMb(s.BandwidthMb),
            ValidateRange(s.DashboardPort, 1024, 65535, "Dashboard port"),
            ValidateRange(s.MaxChartPoints, 100, 100000, "Max chart points"),
            ValidateRange(s.CertExpiryWarningDays, 1, 365, "Certificate expiry warning days"),
            ValidateDoubleRange(s.JitterWarningMs, 0, 5000, "Jitter warning threshold")
        };
        foreach (var c in checks) if (!c.Valid) return c;
        if (s.LatencyWarningMs < 0) return (false, "Latency thresholds must not be negative.");
        if (s.LatencyCriticalMs < s.LatencyWarningMs) return (false, "Critical latency threshold must be above the warning threshold.");
        if (s.LossWarningPercent < 0 || s.LossWarningPercent > 100) return (false, "Loss thresholds must be between 0 and 100 percent.");
        if (s.LossCriticalPercent < s.LossWarningPercent) return (false, "Critical loss threshold must be above the warning threshold.");
        if (s.DnsResolvers.Count == 0) return (false, "At least one DNS resolver must be configured.");
        var weights = ValidateScoringWeights(s);
        if (!weights.Valid) return weights;
        var reportDir = ValidateReportDirectory(s.ReportDirectory);
        if (!reportDir.Valid) return reportDir;
        var probes = ValidateProbeTargets(s.InternetProbeHost, s.DnsProbeHost, s.HttpProbeUrl);
        if (!probes.Valid) return probes;
        return (true, string.Empty);
    }

    /// <summary>Scoring weights must be non-negative and must sum to more than zero.</summary>
    public static (bool Valid, string Error) ValidateScoringWeights(Core.Options.AppSettings s)
    {
        var weights = new (string Name, double Value)[]
        {
            ("latency", s.WeightLatency), ("packet loss", s.WeightPacketLoss), ("jitter", s.WeightJitter),
            ("stability", s.WeightStability), ("DNS", s.WeightDns), ("connectivity", s.WeightConnectivity)
        };
        foreach (var w in weights)
            if (double.IsNaN(w.Value) || w.Value < 0)
                return (false, $"The {w.Name} scoring weight must be zero or positive.");
        if (weights.Sum(w => w.Value) <= 0)
            return (false, "At least one scoring weight must be greater than zero.");
        return (true, string.Empty);
    }

    /// <summary>Empty falls back to the default documents root; otherwise the path must be well-formed
    /// (absolute paths must be rooted; relative names must not contain invalid path characters).</summary>
    public static (bool Valid, string Error) ValidateReportDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return (true, string.Empty);
        var dir = directory!.Trim();
        if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return (false, "The report directory contains invalid characters.");
        if (Path.IsPathRooted(dir) && !Path.IsPathFullyQualified(dir))
            return (false, $"'{dir}' is not a valid absolute path.");
        try { _ = Path.GetFullPath(dir); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return (false, $"'{dir}' is not a valid report directory path.");
        }
        return (true, string.Empty);
    }

    /// <summary>Probe targets: IP/hostname for ping and DNS, absolute http(s) URL for the HTTP probe.</summary>
    public static (bool Valid, string Error) ValidateProbeTargets(string? internetHost, string? dnsName, string? httpUrl)
    {
        if (!string.IsNullOrWhiteSpace(internetHost) && !ValidateHost(internetHost).Valid)
            return (false, $"'{internetHost}' is not a valid Internet probe host.");
        if (!string.IsNullOrWhiteSpace(dnsName) && !ValidateHost(dnsName).Valid)
            return (false, $"'{dnsName}' is not a valid DNS probe name.");
        if (!string.IsNullOrWhiteSpace(httpUrl) &&
            (!Uri.TryCreate(httpUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
            return (false, "The HTTP probe target must be an absolute http(s) URL.");
        return (true, string.Empty);
    }
}
