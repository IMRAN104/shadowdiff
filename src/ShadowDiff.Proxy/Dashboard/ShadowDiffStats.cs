using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Dashboard;

/// <summary>Payload of <c>GET /shadowdiff/stats</c> and the model for the dashboard.</summary>
/// <param name="GeneratedAt">When the snapshot was taken.</param>
/// <param name="Counters">Pipeline counters.</param>
/// <param name="Queue">Current queue depth and capacity.</param>
/// <param name="RejectedRecords">Diffs not stored because a store cardinality cap was reached.</param>
/// <param name="Endpoints">Per-endpoint drift, most diffs first.</param>
/// <param name="ExamplesRetained">
/// Whether example values are kept (<c>RetainExamples</c>); otherwise payloads are <see langword="null"/>
/// (except recognized budget names on <c>ComparisonTruncated</c> markers).
/// </param>
public sealed record ShadowDiffStats(
    DateTimeOffset GeneratedAt,
    ShadowCounters Counters,
    QueueStats Queue,
    long RejectedRecords,
    IReadOnlyList<EndpointSnapshot> Endpoints,
    bool ExamplesRetained)
{
    public static ShadowDiffStats Create(ShadowMetrics metrics, ShadowQueue queue, IDiffStore store, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);

        var snapshot = store.GetSnapshot();
        return new ShadowDiffStats(
            time.GetUtcNow(),
            metrics.Snapshot(),
            new QueueStats(queue.Count, queue.Capacity),
            snapshot.RejectedRecords,
            snapshot.Endpoints,
            snapshot.ExamplesRetained);
    }
}

/// <param name="Depth">Jobs currently buffered.</param>
/// <param name="Capacity">Maximum buffered jobs before shedding.</param>
public sealed record QueueStats(int Depth, int Capacity);
