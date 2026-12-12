using ShadowDiff.Core.Diffing;

namespace ShadowDiff.Proxy.Storage;

/// <summary>Aggregates comparison outcomes per endpoint and per (JSON path, diff kind).</summary>
public interface IDiffStore
{
    /// <summary>Records one completed comparison; <paramref name="diffs"/> may be empty (responses matched).</summary>
    void Record(string method, string path, IReadOnlyList<JsonDiff> diffs, DateTimeOffset observedAt);

    DiffStoreSnapshot GetSnapshot();
}

/// <summary>All endpoints, most drift first.</summary>
/// <param name="Endpoints">Per-endpoint aggregates.</param>
/// <param name="RejectedRecords">Diffs not stored because a cardinality cap was reached.</param>
/// <param name="ExamplesRetained">
/// Whether example values are kept. When <see langword="false"/> (the default) example payloads are <see langword="null"/>,
/// except that <see cref="DiffKind.ComparisonTruncated"/> markers may keep a recognized
/// <see cref="ComparisonTruncationReason"/> budget name in <see cref="DiffAggregateSnapshot.ExamplePrimary"/>.
/// </param>
public sealed record DiffStoreSnapshot(IReadOnlyList<EndpointSnapshot> Endpoints, long RejectedRecords, bool ExamplesRetained);

/// <param name="Endpoint">Method and normalized path, e.g. <c>GET /orders/{id}</c>.</param>
/// <param name="Compared">Comparisons recorded for this endpoint.</param>
/// <param name="WithDiffs">Comparisons that found at least one diff.</param>
/// <param name="TotalDiffs">Sum of diffs across comparisons (a <c>ComparisonTruncated</c> marker is not counted).</param>
/// <param name="Diffs">Per (path, kind) aggregates, most frequent first.</param>
public sealed record EndpointSnapshot(
    string Endpoint,
    long Compared,
    long WithDiffs,
    long TotalDiffs,
    IReadOnlyList<DiffAggregateSnapshot> Diffs);

/// <param name="Path">JSON path, e.g. <c>$.total</c>.</param>
/// <param name="Kind">Diff kind.</param>
/// <param name="Count">Occurrences.</param>
/// <param name="FirstSeen">First occurrence.</param>
/// <param name="LastSeen">Most recent occurrence.</param>
/// <param name="ExamplePrimary">Primary value of the most recent occurrence.</param>
/// <param name="ExampleShadow">Shadow value of the most recent occurrence.</param>
public sealed record DiffAggregateSnapshot(
    string Path,
    DiffKind Kind,
    long Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string? ExamplePrimary,
    string? ExampleShadow);
