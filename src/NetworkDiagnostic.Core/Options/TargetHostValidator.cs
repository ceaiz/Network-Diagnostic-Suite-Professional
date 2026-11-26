using System.Net;
using System.Net.Sockets;

namespace NetworkDiagnostic.Core.Options;

/// <summary>Why a monitor-target host value was rejected (v2.7.0, Phase 0.2).</summary>
public enum TargetHostValidationReason
{
    None = 0,
    Empty,
    InvalidCharacters,
    InvalidHostname,
    InvalidIpAddress,
    Duplicate,
}

/// <summary>Result of validating / building monitor targets.</summary>
public sealed record TargetHostValidationResult(bool IsValid, TargetHostValidationReason Reason, string Host)
{
    public static TargetHostValidationResult Ok(string host) => new(true, TargetHostValidationReason.None, host);
    public static TargetHostValidationResult Fail(TargetHostValidationReason reason, string host) => new(false, reason, host);
}

/// <summary>One row that failed validation while building monitor targets.</summary>
public sealed record MonitorTargetIssue(int RowIndex, string Name, string Host, TargetHostValidationReason Reason);

/// <summary>Outcome of <see cref="TargetHostValidator.BuildMonitorTargets"/>.</summary>
public sealed record MonitorTargetBuildResult(IReadOnlyList<MonitorTarget> Targets, IReadOnlyList<MonitorTargetIssue> Issues);

/// <summary>
/// Service-level host validation for multi-target monitoring (v2.7.0, Phase 0.2).
/// Accepts valid hostnames, IPv4 and IPv6 addresses; rejects empty/garbage
/// with a reason instead of silently dropping the row. Pure and testable —
/// the GUI save path uses it so invalid entries surface localized feedback.
/// </summary>
public static class TargetHostValidator
{
    public static TargetHostValidationResult Validate(string? rawHost)
    {
        var host = (rawHost ?? string.Empty).Trim();
        if (host.Length == 0)
            return TargetHostValidationResult.Fail(TargetHostValidationReason.Empty, host);
        if (IsValidIp(host))
            return TargetHostValidationResult.Ok(host);
        // URLs, paths, whitespace, wildcards and underscores are not hosts
        // (':' remains legal only inside an IPv6 literal, handled above/below).
        if (host.Any(char.IsWhiteSpace) || host.Contains('/') || host.Contains('\\') ||
            host.Contains('*') || host.Contains('?') || host.Contains('#') ||
            host.Contains('@') || host.Contains('_'))
            return TargetHostValidationResult.Fail(TargetHostValidationReason.InvalidCharacters, host);
        // A value made only of digits/dots (or containing ':') that is not a
        // valid IP is an invalid IP, not a hostname.
        if (host.Contains(':') || host.All(c => char.IsDigit(c) || c == '.'))
            return TargetHostValidationResult.Fail(TargetHostValidationReason.InvalidIpAddress, host);
        return Uri.CheckHostName(host) == UriHostNameType.Dns
            ? TargetHostValidationResult.Ok(host)
            : TargetHostValidationResult.Fail(TargetHostValidationReason.InvalidHostname, host);
    }

    public static bool IsValid(string? rawHost) => Validate(rawHost).IsValid;

    private static bool IsValidIp(string host) =>
        IPAddress.TryParse(host, out var ip) &&
        (ip.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6);

    /// <summary>
    /// Builds monitor targets from raw rows. Valid rows become targets
    /// (duplicates by host+kind+port, case-insensitive, keep the first and
    /// report the rest); invalid rows are reported in
    /// <see cref="MonitorTargetBuildResult.Issues"/> — never silently dropped.
    /// </summary>
    public static MonitorTargetBuildResult BuildMonitorTargets(
        IEnumerable<(string Name, string Host, string Group, MonitorTargetKind Kind, string HttpUrl, int Port, bool AlertsEnabled)> rows)
    {
        var targets = new List<MonitorTarget>();
        var issues = new List<MonitorTargetIssue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var row in rows)
        {
            index++;
            var result = Validate(row.Host);
            if (!result.IsValid)
            {
                issues.Add(new MonitorTargetIssue(index, row.Name?.Trim() ?? string.Empty, row.Host?.Trim() ?? string.Empty, result.Reason));
                continue;
            }
            var key = FormattableString.Invariant($"{result.Host}|{row.Kind}|{row.Port}");
            if (!seen.Add(key))
            {
                issues.Add(new MonitorTargetIssue(index, row.Name?.Trim() ?? string.Empty, result.Host, TargetHostValidationReason.Duplicate));
                continue;
            }
            targets.Add(new MonitorTarget
            {
                Name = row.Name?.Trim() ?? string.Empty,
                Host = result.Host,
                Group = row.Group?.Trim() ?? string.Empty,
                Kind = row.Kind,
                HttpUrl = row.HttpUrl?.Trim() ?? string.Empty,
                Port = row.Port,
                AlertsEnabled = row.AlertsEnabled,
            });
        }
        return new MonitorTargetBuildResult(targets, issues);
    }
}
