namespace NetworkDiagnostic.Core.Services;

/// <summary>
/// Pure history-retention cutoff logic (v2.7.0, Phase 2 §2.8), shared by
/// the startup purge, the periodic <c>RetentionService</c> and the tests:
/// given the configured retention period and "now", the cutoff is the
/// instant before which records are old enough to delete. A period of
/// 0 days (or less) means "keep everything" — no cutoff, no purge.
/// Records AT or after the cutoff are never deleted; the repositories
/// delete strictly older rows only.
/// </summary>
public static class HistoryRetention
{
    /// <summary>The cutoff for <paramref name="retentionDays"/>, or null
    /// when retention is disabled (days ≤ 0 = keep everything).</summary>
    public static DateTimeOffset? ComputeCutoff(int retentionDays, DateTimeOffset now) =>
        retentionDays > 0 ? now.AddDays(-retentionDays) : null;
}
