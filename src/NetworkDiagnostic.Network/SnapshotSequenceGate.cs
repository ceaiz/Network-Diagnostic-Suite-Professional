namespace NetworkDiagnostic.Network;

/// <summary>
/// Monotonic sequencing for asynchronously published snapshots (v2.7.0
/// Phase 0.4). The Inspector's chart tick reads a fresh aggregator snapshot
/// synchronously, then finishes asynchronously (destination enrichment);
/// before this gate, a slow older tick could complete after a newer tick
/// and overwrite the display with stale data. The producer calls
/// <see cref="Next"/> when it takes its snapshot and
/// <see cref="TryApply"/> when it is ready to publish: the publish succeeds
/// only when no newer snapshot has already been applied. Thread-safe;
/// sequences start at 1 (0 means "nothing applied yet").
/// </summary>
public sealed class SnapshotSequenceGate
{
    private long _issued;
    private long _applied;

    /// <summary>Issues the sequence number for a newly taken snapshot.</summary>
    public long Next() => Interlocked.Increment(ref _issued);

    /// <summary>The most recently issued sequence.</summary>
    public long LatestIssued => Volatile.Read(ref _issued);

    /// <summary>The most recently applied sequence (0 = none).</summary>
    public long LastApplied => Volatile.Read(ref _applied);

    /// <summary>True when <paramref name="sequence"/> is still the newest
    /// issued sequence (no newer snapshot exists yet).</summary>
    public bool IsCurrent(long sequence) => sequence == Volatile.Read(ref _issued);

    /// <summary>
    /// Marks <paramref name="sequence"/> as published and returns true, or
    /// returns false when a newer sequence was already applied — the caller
    /// must drop its stale snapshot instead of publishing it.
    /// </summary>
    public bool TryApply(long sequence)
    {
        while (true)
        {
            var applied = Volatile.Read(ref _applied);
            if (sequence <= applied) return false;
            if (Interlocked.CompareExchange(ref _applied, sequence, applied) == applied) return true;
        }
    }
}
