namespace NetworkDiagnostic.Core.Services;

/// <summary>What the Live Traffic pipeline is actually doing, as opposed
/// to what a single progress counter suggests (v2.9.2, Bug 1).</summary>
public enum CaptureHealth
{
    /// <summary>Packets are reaching the buffer.</summary>
    Producing,

    /// <summary>The capture loop is alive and iterating, but no frame has
    /// EVER arrived on the selected adapter. That is a wrong/silent
    /// adapter (e.g. the traffic flows through a VPN tunnel on another
    /// adapter), not a wedged pipeline: rebuilding the session on the
    /// same adapter can never fix it.</summary>
    NoTrafficOnAdapter,

    /// <summary>No production AND the loop is not advancing (or frames
    /// arrived before and then stopped): a genuine stall — the watchdog's
    /// restart/give-up machinery applies.</summary>
    Silent,
}

/// <summary>
/// v2.9.2 (Bug 1): separates "no traffic on this adapter" from a true
/// pipeline stall. Up to 2.9.1 the Inspector's watchdog was fed only the
/// lifetime enqueued counter, so a healthy capture loop bound to a
/// silent adapter (the owner's exact case: loop counter advancing,
/// captured = 0, behind a VPN) looked identical to a wedged pipeline and
/// burned all three watchdog restarts rebuilding the same wrong session
/// before giving up. The classifier is a pure function of three signals
/// the stage counters already publish — frames ever received, loop
/// advancing, enqueued advancing — so the distinction is unit-testable
/// without hardware.
/// </summary>
public static class CaptureHealthClassifier
{
    public static CaptureHealth Classify(
        bool framesEverReceived, bool loopAdvancing, bool enqueuedAdvancing)
    {
        if (enqueuedAdvancing) return CaptureHealth.Producing;
        if (!framesEverReceived && loopAdvancing) return CaptureHealth.NoTrafficOnAdapter;
        return CaptureHealth.Silent;
    }
}
