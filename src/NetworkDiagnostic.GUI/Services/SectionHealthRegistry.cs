namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// v2.7.1: the record of the startup self-check and of section-level
/// failures, shown on the System Status page and included in the
/// diagnostics bundle. The v2.7.0 regressions failed silently — the
/// Inspector sat empty with no error and no log entry — so section health
/// is now explicit state: the self-check runs at startup (capture service
/// constructible, Tools and Inspector view-models resolvable), and a
/// section failure is recorded here instead of vanishing.
/// Written at startup and from the UI thread; plain properties suffice.
/// </summary>
public sealed class SectionHealthRegistry
{
    /// <summary>Result text used when a probe succeeded.</summary>
    public const string Ok = "OK";

    /// <summary>Startup probe: the capture service could be constructed.</summary>
    public string CaptureConstruction { get; private set; } = "Not checked";

    /// <summary>Startup probe: the Tools view-model and its services resolve.</summary>
    public string ToolsResolution { get; private set; } = "Not checked";

    /// <summary>Startup probe: the Traffic Inspector view-model resolves.</summary>
    public string InspectorResolution { get; private set; } = "Not checked";

    /// <summary>True once <see cref="RecordSelfCheck"/> has run.</summary>
    public bool SelfCheckRan { get; private set; }

    /// <summary>Most recent Live Traffic failure text (start or mid-run), if any.</summary>
    public string? LastTrafficError { get; private set; }

    /// <summary>v2.9.0 (Part 0, item 1): most recent pipeline-watchdog
    /// event across all watched pipelines (stall detected, restart,
    /// give-up), most recent first wins. Null until the first event.</summary>
    public string? LastWatchdogEvent { get; private set; }

    /// <summary>v2.9.0: total watchdog restarts performed this session.</summary>
    public int WatchdogRestartCount { get; private set; }

    /// <summary>Records the three startup probe results.</summary>
    public void RecordSelfCheck(string captureConstruction, string toolsResolution, string inspectorResolution)
    {
        CaptureConstruction = captureConstruction;
        ToolsResolution = toolsResolution;
        InspectorResolution = inspectorResolution;
        SelfCheckRan = true;
    }

    /// <summary>Records (or clears, with null) the latest Live Traffic error.</summary>
    public void RecordTrafficError(string? error) => LastTrafficError = error;

    /// <summary>v2.9.0: records a pipeline-watchdog event for the System
    /// Status page and the diagnostics bundle.</summary>
    public void RecordWatchdogEvent(string text, bool wasRestart = false)
    {
        LastWatchdogEvent = text;
        if (wasRestart) WatchdogRestartCount++;
    }

    /// <summary>True when every startup probe passed.</summary>
    public bool AllHealthy =>
        CaptureConstruction == Ok && ToolsResolution == Ok && InspectorResolution == Ok;
}
