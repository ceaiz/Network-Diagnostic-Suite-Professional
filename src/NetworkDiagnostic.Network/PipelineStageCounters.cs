using System.Globalization;

namespace NetworkDiagnostic.Network;

/// <summary>
/// v2.9.1 (Item 1): per-stage counters for the Live Traffic pipeline —
/// device → captured → decoded → attributed → enqueued → aggregated —
/// plus the live buffer depth. In 2.9.0 the ONLY production signal was
/// the ring-buffer count, so when the owner's capture stalled at ~443
/// items the Diagnostics Log could not say WHICH stage had stopped:
/// the watchdog knew the total, nothing else. These counters are
/// lifetime (they survive a session rebuild — that monotonicity is what
/// lets the watchdog's progress feed stay meaningful across restarts)
/// and are written with interlocked operations on the capture thread;
/// snapshots are cheap reads any thread may take at any time.
/// </summary>
public sealed class PipelineStageCounters
{
    private long _deviceFrames;
    private long _loopIterations;
    private long _captured;
    private long _decoded;
    private long _decodeDropped;
    private long _attributed;
    private long _enqueued;
    private long _aggregated;
    private long _lastDeviceFrameUtcTicks;
    private long _lastEnqueuedUtcTicks;

    /// <summary>Frames the capture backend (pcap / raw socket) actually
    /// delivered. If this stops while the backend claims to run, the
    /// device/handle is the dead stage.</summary>
    public long DeviceFrames => Interlocked.Read(ref _deviceFrames);

    /// <summary>Capture-loop iterations (GetNextPacket calls) — the loop
    /// heartbeat: a loop that is alive but starved keeps iterating.</summary>
    public long LoopIterations => Interlocked.Read(ref _loopIterations);

    /// <summary>Frames handed to the ingest funnel (device frames plus
    /// any IngestFrame replay/test traffic).</summary>
    public long Captured => Interlocked.Read(ref _captured);

    /// <summary>Frames the decoder turned into packets.</summary>
    public long Decoded => Interlocked.Read(ref _decoded);

    /// <summary>Frames the decoder rejected (returned null) — counted so
    /// Captured always equals Decoded + DecodeDropped.</summary>
    public long DecodeDropped => Interlocked.Read(ref _decodeDropped);

    /// <summary>Packets that completed process attribution.</summary>
    public long Attributed => Interlocked.Read(ref _attributed);

    /// <summary>Packets stored in the ring buffer. This is the watchdog's
    /// progress signal: lifetime and monotonic across session rebuilds,
    /// unlike the per-session buffer count the 2.9 watchdog was fed
    /// (which froze at the dead session's total and would have RESET
    /// on a rebuild, masking a still-dead pipeline as progress).</summary>
    public long Enqueued => Interlocked.Read(ref _enqueued);

    /// <summary>Packets folded into the aggregator.</summary>
    public long Aggregated => Interlocked.Read(ref _aggregated);

    /// <summary>Records one frame delivered by the capture backend.</summary>
    public void RecordDeviceFrame()
    {
        Interlocked.Increment(ref _deviceFrames);
        Interlocked.Exchange(ref _lastDeviceFrameUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
    }

    /// <summary>Records one capture-loop iteration (heartbeat).</summary>
    public void RecordLoopIteration() => Interlocked.Increment(ref _loopIterations);

    /// <summary>Records one frame entering the ingest funnel.</summary>
    public void RecordCaptured() => Interlocked.Increment(ref _captured);

    /// <summary>Records one successfully decoded packet.</summary>
    public void RecordDecoded() => Interlocked.Increment(ref _decoded);

    /// <summary>Records one frame the decoder rejected.</summary>
    public void RecordDecodeDropped() => Interlocked.Increment(ref _decodeDropped);

    /// <summary>Records one packet that completed attribution.</summary>
    public void RecordAttributed() => Interlocked.Increment(ref _attributed);

    /// <summary>Records one packet stored in the ring buffer.</summary>
    public void RecordEnqueued()
    {
        Interlocked.Increment(ref _enqueued);
        Interlocked.Exchange(ref _lastEnqueuedUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
    }

    /// <summary>Records one packet folded into the aggregator.</summary>
    public void RecordAggregated() => Interlocked.Increment(ref _aggregated);

    /// <summary>Takes a consistent-enough snapshot for logging: counters
    /// are read independently (a frame in flight may appear in an earlier
    /// stage than a later one by one count — exactly the in-flight frame
    /// the snapshot exists to reveal).</summary>
    public PipelineStageSnapshot Snapshot(int sessionGeneration, string? backend,
        long bufferDepth, long bufferDropped, int ingestErrors)
    {
        var lastDevice = Interlocked.Read(ref _lastDeviceFrameUtcTicks);
        var lastEnqueued = Interlocked.Read(ref _lastEnqueuedUtcTicks);
        return new PipelineStageSnapshot(
            sessionGeneration, backend,
            DeviceFrames, LoopIterations, Captured, Decoded, DecodeDropped,
            Attributed, Enqueued, Aggregated, bufferDepth, bufferDropped, ingestErrors,
            lastDevice == 0 ? null : new DateTimeOffset(lastDevice, TimeSpan.Zero),
            lastEnqueued == 0 ? null : new DateTimeOffset(lastEnqueued, TimeSpan.Zero),
            DateTimeOffset.UtcNow);
    }
}

/// <summary>One point-in-time read of every Live Traffic pipeline stage
/// (v2.9.1, Item 1). <see cref="Format"/> renders the single log line the
/// watchdog and the periodic pipeline log emit — from the Diagnostics
/// Log alone it must be possible to see which stage stopped.</summary>
public sealed record PipelineStageSnapshot(
    int SessionGeneration, string? Backend,
    long DeviceFrames, long LoopIterations, long Captured, long Decoded, long DecodeDropped,
    long Attributed, long Enqueued, long Aggregated,
    long BufferDepth, long BufferDropped, int IngestErrors,
    DateTimeOffset? LastDeviceFrameAt, DateTimeOffset? LastEnqueuedAt,
    DateTimeOffset TakenAt)
{
    private static string Age(DateTimeOffset? at, DateTimeOffset now) =>
        at is null ? "never"
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, (now - at.Value).TotalSeconds):0.0}s ago");

    /// <summary>The one-line form written to the Diagnostics Log.</summary>
    public string Format() => string.Create(CultureInfo.InvariantCulture,
        $"pipeline[session {SessionGeneration}, backend {Backend ?? "none"}]: " +
        $"device={DeviceFrames} (last {Age(LastDeviceFrameAt, TakenAt)}), loop={LoopIterations}, " +
        $"captured={Captured}, decoded={Decoded}, decodeDropped={DecodeDropped}, attributed={Attributed}, " +
        $"enqueued={Enqueued} (last {Age(LastEnqueuedAt, TakenAt)}), aggregated={Aggregated}, " +
        $"bufferDepth={BufferDepth}, bufferDropped={BufferDropped}, ingestErrors={IngestErrors}");
}
