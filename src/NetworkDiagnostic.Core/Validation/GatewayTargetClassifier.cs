using System.Net;
using System.Net.Sockets;

namespace NetworkDiagnostic.Core.Validation;

/// <summary>Problems detected with a configured gateway target (v2.3.0).
/// Flags so a target can be wrong in more than one way at once
/// (session_19: gateway = youtube.com was both a public hostname AND —
/// had it matched — would have duplicated the Internet path).</summary>
[Flags]
public enum GatewayTargetIssues
{
    None = 0,
    /// <summary>Gateway target equals the Internet probe target after normalization.</summary>
    SameAsInternetTarget = 1,
    /// <summary>Gateway target is a hostname, not an IP literal: treated as a
    /// public host name for this warning (no DNS resolution is performed).</summary>
    PublicHostname = 2,
    /// <summary>Gateway target is an IP literal outside the private / loopback /
    /// link-local ranges — i.e. a public Internet address, not a LAN hop.</summary>
    PublicAddress = 4,
    /// <summary>Recent gateway samples are implausibly slow for a LAN hop
    /// (median above <see cref="GatewayTargetClassifier.LanPlausibilityThresholdMs"/>).</summary>
    ImplausibleLatency = 8
}

/// <summary>Result of classifying a gateway target. <see cref="Gateway"/> and
/// <see cref="Internet"/> are the normalized forms used for comparison.</summary>
public sealed record GatewayTargetClassification(
    GatewayTargetIssues Issues, string? Gateway, string? Internet)
{
    public bool HasIssue => Issues != GatewayTargetIssues.None;
    public bool IsSameAsInternet => Issues.HasFlag(GatewayTargetIssues.SameAsInternetTarget);
    public bool IsPublic => Issues.HasFlag(GatewayTargetIssues.PublicHostname)
        || Issues.HasFlag(GatewayTargetIssues.PublicAddress);
}

/// <summary>
/// Pure, allocation-light classifier for gateway-target misconfiguration
/// (v2.3.0, from session_19: gateway set to youtube.com made GatewayMs ≈
/// InternetMs ≈ 210 ms, HttpMs ≈ 2,100 ms, and fired misleading LAN
/// latency/jitter warnings). No DNS resolution and no I/O: a host name that
/// is not an IP literal is classified as a public host name by rule, so this
/// is safe to call on the UI thread on every keystroke.
/// </summary>
public static class GatewayTargetClassifier
{
    /// <summary>A real LAN gateway hop is a local switch/router: single-digit
    /// milliseconds wired, low tens on Wi-Fi. A sustained median above this
    /// is not a LAN hop — it is an Internet path being measured twice.</summary>
    public const double LanPlausibilityThresholdMs = 50.0;

    /// <summary>Minimum paired rounds before the runtime "same path" hint fires.</summary>
    public const int MinPlausibilitySamples = 3;

    /// <summary>Classifies <paramref name="gatewayTarget"/> against
    /// <paramref name="internetTarget"/>. A null/blank gateway means
    /// auto-detection and is never an issue.</summary>
    public static GatewayTargetClassification Classify(string? gatewayTarget, string? internetTarget)
    {
        var gateway = NormalizeTarget(gatewayTarget);
        var internet = NormalizeTarget(internetTarget);
        if (gateway is null) return new GatewayTargetClassification(GatewayTargetIssues.None, null, internet);

        var issues = GatewayTargetIssues.None;
        if (internet is not null && string.Equals(gateway, internet, StringComparison.OrdinalIgnoreCase))
            issues |= GatewayTargetIssues.SameAsInternetTarget;

        if (IPAddress.TryParse(gateway, out var address))
        {
            if (!IsPrivateOrLocal(address)) issues |= GatewayTargetIssues.PublicAddress;
        }
        else
        {
            // Not an IP literal ⇒ a host name. Per the v2.3.0 rule this counts
            // as a public host name for the warning: resolving it here would
            // need DNS (never on the UI thread) and a public name can never
            // be proven to be the LAN gateway anyway.
            issues |= GatewayTargetIssues.PublicHostname;
        }
        return new GatewayTargetClassification(issues, gateway, internet);
    }

    /// <summary>True when <paramref name="address"/> is loopback, RFC 1918
    /// private, IPv6 unique-local, or link-local — the ranges a real default
    /// gateway can plausibly live in.</summary>
    public static bool IsPrivateOrLocal(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (IPAddress.IsLoopback(address)) return true;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10                                        // 10.0.0.0/8
                || (b[0] == 172 && b[1] is >= 16 and <= 31)           // 172.16.0.0/12
                || (b[0] == 192 && b[1] == 168)                       // 192.168.0.0/16
                || (b[0] == 169 && b[1] == 254);                      // 169.254.0.0/16 link-local
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            var uniqueLocal = (b[0] & 0xFE) == 0xFC;                  // fc00::/7
            var linkLocal = b[0] == 0xFE && (b[1] & 0xC0) == 0x80;    // fe80::/10
            return uniqueLocal || linkLocal;
        }
        return false;
    }

    /// <summary>Median of the non-null samples, or null when there are none.</summary>
    public static double? Median(IEnumerable<double?> samples)
    {
        var values = samples.Where(s => s.HasValue).Select(s => s!.Value).OrderBy(v => v).ToList();
        return values.Count == 0 ? null : MedianSorted(values);
    }

    /// <summary>Median of the samples, or null when there are none.</summary>
    public static double? Median(IEnumerable<double> samples)
    {
        var values = samples.OrderBy(v => v).ToList();
        return values.Count == 0 ? null : MedianSorted(values);
    }

    private static double MedianSorted(List<double> sorted) =>
        sorted.Count % 2 == 1
            ? sorted[sorted.Count / 2]
            : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2.0;

    /// <summary>Runtime plausibility (static part): true when the median
    /// gateway latency exceeds <see cref="LanPlausibilityThresholdMs"/> —
    /// sustained, not a single spike, because a median is used.</summary>
    public static bool HasImplausibleLatency(IEnumerable<double?> gatewaySamplesMs)
    {
        var median = Median(gatewaySamplesMs);
        return median.HasValue && median.Value > LanPlausibilityThresholdMs;
    }

    /// <summary>Runtime plausibility (same-path part): true when at least
    /// <see cref="MinPlausibilitySamples"/> paired rounds exist, the gateway
    /// median is implausible for a LAN hop, and the gateway and Internet
    /// medians track each other within 15% — the signature of one Internet
    /// path being measured twice (session_19: 210 ms vs 210 ms).</summary>
    public static bool LooksLikeSamePath(
        IReadOnlyList<double?> gatewaySamplesMs, IReadOnlyList<double?> internetSamplesMs)
    {
        var pairs = Math.Min(gatewaySamplesMs.Count, internetSamplesMs.Count);
        if (pairs < MinPlausibilitySamples) return false;
        var gatewayMedian = Median(gatewaySamplesMs.Take(pairs));
        var internetMedian = Median(internetSamplesMs.Take(pairs));
        if (!gatewayMedian.HasValue || !internetMedian.HasValue) return false;
        if (gatewayMedian.Value <= LanPlausibilityThresholdMs) return false;
        var larger = Math.Max(gatewayMedian.Value, internetMedian.Value);
        return larger > 0 && Math.Abs(gatewayMedian.Value - internetMedian.Value) / larger <= 0.15;
    }

    /// <summary>Human-readable warning for a classification, or null when
    /// there is nothing to warn about. The wording states the consequence
    /// (same path measured twice, misleading LAN warnings), not just the fact.</summary>
    public static string? BuildWarning(GatewayTargetClassification classification)
    {
        ArgumentNullException.ThrowIfNull(classification);
        if (!classification.HasIssue || classification.Gateway is null) return null;
        var reasons = new List<string>();
        if (classification.IsSameAsInternet)
            reasons.Add($"it is the same target as the Internet probe ('{classification.Internet}')");
        if (classification.Issues.HasFlag(GatewayTargetIssues.PublicHostname))
            reasons.Add("it is a public host name, not a private LAN address");
        if (classification.Issues.HasFlag(GatewayTargetIssues.PublicAddress))
            reasons.Add("it is a public IP address, not a private LAN address");
        return $"Gateway target '{classification.Gateway}' looks wrong: {string.Join("; ", reasons)}. "
            + "Gateway and Internet will measure nearly the same path, so LAN latency/jitter warnings may mislead. "
            + "Use your router's private IP (for example 192.168.1.1) as the gateway target, or leave it empty for auto-detection.";
    }

    /// <summary>Warning for the runtime same-path hint.</summary>
    public static string BuildPlausibilityWarning(double gatewayMedianMs) =>
        $"Gateway latency is implausibly high for a LAN hop (median {gatewayMedianMs:F0} ms over the recent samples, "
        + $"LAN threshold {LanPlausibilityThresholdMs:F0} ms) and tracks the Internet latency closely — "
        + "the gateway target is probably a public host, so Gateway and Internet are measuring nearly the same path "
        + "and LAN latency/jitter warnings may mislead.";

    /// <summary>Normalization for comparison: trims, drops any scheme
    /// ("https://youtube.com/" → "youtube.com"), any path/query, a trailing
    /// dot and a trailing numeric port, and lower-cases. Returns null for
    /// blank input.</summary>
    public static string? NormalizeTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var value = target.Trim();
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
                value = uri.Host;
            else
                value = value[(value.IndexOf("://", StringComparison.Ordinal) + 3)..];
        }
        var slash = value.IndexOfAny(['/', '?', '#']);
        if (slash >= 0) value = value[..slash];
        value = value.TrimEnd('.');
        // Strip a single ":port" suffix (never an IPv6 literal's inner colons).
        if (!value.StartsWith('[') && value.Count(c => c == ':') == 1)
        {
            var colon = value.IndexOf(':');
            if (int.TryParse(value[(colon + 1)..], out _)) value = value[..colon];
        }
        if (value.StartsWith('[') && value.EndsWith(']')) value = value[1..^1];
        value = value.Trim().TrimEnd('.').ToLowerInvariant();
        return value.Length == 0 ? null : value;
    }
}
