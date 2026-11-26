namespace NetworkDiagnostic.Network;

/// <summary>
/// v2.7.1: fault containment for per-packet ingest. Before the hotfix the
/// capture loops called the packet handler unguarded: a single exception
/// faulted the SharpPcap loop task, the fault was never observed or
/// logged, and the service kept reporting IsRunning — the Inspector sat
/// permanently empty with no error anywhere (the v2.7.0 regression).
/// The guard runs one packet's processing, counts failures, and only
/// gives up after <see cref="MaxConsecutiveErrors"/> failures in a row —
/// at which point the caller stops capture VISIBLY (LastError set,
/// IsRunning false) instead of dying silently. A single bad packet can
/// no longer kill or blank the capture.
/// </summary>
public sealed class PacketIngestGuard
{
    /// <summary>Consecutive per-packet failures tolerated before capture stops visibly.</summary>
    public const int MaxConsecutiveErrors = 50;

    /// <summary>Total ingest failures since this guard was created.</summary>
    public int TotalErrors { get; private set; }

    /// <summary>Failures in a row since the last successful packet.</summary>
    public int ConsecutiveErrors { get; private set; }

    /// <summary>First failure's text (kept for reporting; later ones are counted only).</summary>
    public string? FirstError { get; private set; }

    /// <summary>
    /// Runs one packet's ingest. Returns true to continue capturing
    /// (success, or a tolerated isolated failure); false when the
    /// consecutive-failure threshold was reached and the caller must
    /// stop capture with a visible error.
    /// </summary>
    public bool TryRun(Action ingest)
    {
        ArgumentNullException.ThrowIfNull(ingest);
        try
        {
            ingest();
            ConsecutiveErrors = 0;
            return true;
        }
        catch (Exception ex)
        {
            TotalErrors++;
            ConsecutiveErrors++;
            FirstError ??= $"{ex.GetType().Name}: {ex.Message}";
            return ConsecutiveErrors < MaxConsecutiveErrors;
        }
    }
}
