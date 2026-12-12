namespace ShadowDiff.Proxy.Queueing;

/// <summary>
/// Lock-free counters for the shadow pipeline. Diagnostics-prefix passthroughs, partially-read or aborted
/// requests, closed-queue rejections, and jobs discarded on worker shutdown are not counted.
/// </summary>
public sealed class ShadowMetrics
{
    private long _enqueued;
    private long _dropped;
    private long _skippedNonIdempotent;
    private long _skippedOversize;
    private long _skippedNonJson;
    private long _completed;
    private long _truncated;
    private long _failed;
    private long _totalDiffs;

    /// <summary>Jobs accepted by the queue.</summary>
    public void Enqueued() => Interlocked.Increment(ref _enqueued);

    /// <summary>Jobs shed because the queue was full.</summary>
    public void Dropped() => Interlocked.Increment(ref _dropped);

    /// <summary>Requests not shadowed because their method is not (configured as) idempotent.</summary>
    public void SkippedNonIdempotent() => Interlocked.Increment(ref _skippedNonIdempotent);

    /// <summary>Exchanges not shadowed or not compared because a body exceeded <c>MaxBodyBytes</c>.</summary>
    public void SkippedOversize() => Interlocked.Increment(ref _skippedOversize);

    /// <summary>Exchanges not compared because a response was not identity-encoded JSON.</summary>
    public void SkippedNonJson() => Interlocked.Increment(ref _skippedNonJson);

    /// <summary>Jobs where the shadow was called and the responses compared to completion.</summary>
    public void Completed(int diffCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(diffCount);
        Interlocked.Increment(ref _completed);
        Interlocked.Add(ref _totalDiffs, diffCount);
    }

    /// <summary>
    /// Jobs where the responses were compared but a per-comparison budget stopped the walk early; the recorded
    /// diffs are an incomplete prefix ending in a <c>ComparisonTruncated</c> marker.
    /// </summary>
    public void Truncated(int diffCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(diffCount);
        Interlocked.Increment(ref _truncated);
        Interlocked.Add(ref _totalDiffs, diffCount);
    }

    /// <summary>Jobs where the shadow call failed (error, timeout).</summary>
    public void Failed() => Interlocked.Increment(ref _failed);

    public ShadowCounters Snapshot() => new(
        Interlocked.Read(ref _enqueued),
        Interlocked.Read(ref _dropped),
        Interlocked.Read(ref _skippedNonIdempotent),
        Interlocked.Read(ref _skippedOversize),
        Interlocked.Read(ref _skippedNonJson),
        Interlocked.Read(ref _completed),
        Interlocked.Read(ref _truncated),
        Interlocked.Read(ref _failed),
        Interlocked.Read(ref _totalDiffs));
}

/// <summary>Point-in-time copy of <see cref="ShadowMetrics"/>. Fields are read individually, not atomically as a set.</summary>
public sealed record ShadowCounters(
    long ShadowJobsEnqueued,
    long Dropped,
    long SkippedNonIdempotent,
    long SkippedOversize,
    long SkippedNonJson,
    long Completed,
    long Truncated,
    long Failed,
    long TotalDiffs);
