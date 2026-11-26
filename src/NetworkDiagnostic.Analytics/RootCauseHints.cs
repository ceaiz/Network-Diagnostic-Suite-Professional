namespace NetworkDiagnostic.Analytics;

/// <summary>
/// Structured root-cause hint kinds (v2.6.0, Phase 2). The GUI renders
/// localized (FA/EN) prose from the kind + evidence; Core/Analytics never
/// hardcode display prose for hints.
/// </summary>
public enum HintKind
{
    Unknown,
    /// <summary>Gateway healthy but the Internet path is down/degraded for many targets at once — the shared uplink/ISP.</summary>
    IspOutage,
    /// <summary>The local gateway itself is unreachable or failing — router/modem/LAN segment.</summary>
    LocalGatewayProblem,
    /// <summary>Connectivity works but name resolution is failing or abnormally slow.</summary>
    DnsProblem,
    /// <summary>Only the one target is affected; gateway, DNS and other targets are healthy.</summary>
    TargetSpecific,
    /// <summary>The local segment (Wi-Fi/LAN) is degraded: gateway latency is far above its own baseline while reachable.</summary>
    WifiOrLanSuspect
}

/// <summary>
/// The already-collected signals a root-cause decision is made from. Every
/// field is nullable: an unmeasured signal is "unknown", never silently
/// treated as healthy or as failed. <see cref="MassOutage"/> is the existing
/// <c>OutageCorrelator</c> verdict (most monitored targets down at once).
/// Baseline fields come from the Phase 2 baselines when available.
/// </summary>
public sealed record RootCauseSignals(
    bool? GatewayUp, bool? InternetUp,
    double? GatewayLatencyMs, double? InternetLatencyMs,
    bool? DnsOk, double? DnsMs,
    bool? HttpOk, bool MassOutage,
    double? GatewayBaselineMs = null, double? InternetBaselineMs = null,
    double? PacketLossPercent = null);

/// <summary>A root-cause hint: the kind, a confidence percentage reflecting how
/// directly the evidence points at it, and the exact signals that drove the
/// decision (the GUI shows/renders from these values).</summary>
public sealed record RootCauseHint(HintKind Kind, double ConfidencePercent, RootCauseSignals Evidence);

/// <summary>
/// Pure root-cause decision function (v2.6.0, Phase 2): correlates gateway vs
/// Internet latency/reachability, DNS health, the HTTP probe and the mass-outage
/// correlation into one structured hint. Decision table, first match wins:
///  1. Gateway down → LocalGatewayProblem (the nearest hop is dead; nothing beyond it can be judged).
///  2. Gateway up, Internet down → IspOutage (local segment proven good, shared path broken;
///     confidence rises when the mass-outage correlation agrees).
///  3. Internet up but DNS failing, or DNS slower than max(3× gateway latency, 1000 ms) while
///     HTTP also fails → DnsProblem.
///  4. Gateway latency ≥ max(3× its baseline, baseline + 50 ms) with the Internet also
///     degraded/down → WifiOrLanSuspect (the local segment is the bottleneck).
///     The same gateway elevation with a healthy Internet → LocalGatewayProblem (milder).
///  5. Gateway/DNS/HTTP healthy and only this target's latency is ≥ 2× its baseline (or the
///     target alone is down while the Internet probe is up) → TargetSpecific.
///  6. Otherwise → Unknown (evidence too thin or contradictory; no guess is dressed up as a cause).
/// </summary>
public static class RootCauseAnalyzer
{
    public static RootCauseHint Analyze(RootCauseSignals signals)
    {
        ArgumentNullException.ThrowIfNull(signals);

        // 1. Gateway down.
        if (signals.GatewayUp == false)
            return new RootCauseHint(HintKind.LocalGatewayProblem, 90, signals);

        // 2. Gateway proven up, Internet down.
        if (signals.GatewayUp == true && signals.InternetUp == false)
            return new RootCauseHint(HintKind.IspOutage, signals.MassOutage ? 90 : 80, signals);

        // 3. DNS: resolution failing while the Internet path is up, or DNS is
        //    grossly slower than the gateway round-trip and HTTP (which needs
        //    DNS first) is failing too.
        if (signals.InternetUp == true && signals.DnsOk == false)
            return new RootCauseHint(HintKind.DnsProblem, 85, signals);
        if (signals.DnsMs is { } dnsMs && signals.HttpOk == false
            && dnsMs > Math.Max(3 * (signals.GatewayLatencyMs ?? 0), 1000))
            return new RootCauseHint(HintKind.DnsProblem, 70, signals);

        // 4. Gateway reachable but far above its own baseline.
        if (signals.GatewayLatencyMs is { } gw && signals.GatewayBaselineMs is { } gwBase && gwBase > 0
            && gw >= Math.Max(3 * gwBase, gwBase + 50))
        {
            var internetDegraded = signals.InternetUp == false
                || (signals.InternetLatencyMs is { } net && signals.InternetBaselineMs is { } netBase
                    && netBase > 0 && net >= 2 * netBase)
                || signals.PacketLossPercent is > 5;
            return internetDegraded
                ? new RootCauseHint(HintKind.WifiOrLanSuspect, 65, signals)
                : new RootCauseHint(HintKind.LocalGatewayProblem, 55, signals);
        }

        // 5. Everything shared is healthy; only this target looks wrong.
        if (signals.GatewayUp == true && signals.InternetUp == true && signals.DnsOk != false)
        {
            if (signals.InternetLatencyMs is { } net2 && signals.InternetBaselineMs is { } netBase2
                && netBase2 > 0 && net2 >= 2 * netBase2)
                return new RootCauseHint(HintKind.TargetSpecific, 60, signals);
            if (signals.HttpOk == false)
                return new RootCauseHint(HintKind.TargetSpecific, 55, signals);
        }

        // 6. Not enough (or contradictory) evidence.
        return new RootCauseHint(HintKind.Unknown, 0, signals);
    }
}
