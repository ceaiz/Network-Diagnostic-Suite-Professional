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
            ValidateRange(s.DashboardPort, 1024, 65535, "Dashboard port")
        };
        foreach (var c in checks) if (!c.Valid) return c;
        if (s.LatencyCriticalMs < s.LatencyWarningMs) return (false, "Critical latency threshold must be above the warning threshold.");
        if (s.LossCriticalPercent < s.LossWarningPercent) return (false, "Critical loss threshold must be above the warning threshold.");
        if (s.DnsResolvers.Count == 0) return (false, "At least one DNS resolver must be configured.");
        return (true, string.Empty);
    }
}
