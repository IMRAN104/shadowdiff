using System.Collections.Concurrent;
using ShadowDiff.Core.Diffing;

namespace ShadowDiff.Proxy.Storage;

/// <summary>
/// Process-local <see cref="IDiffStore"/>. Keys are (endpoint, JSON path, kind); paths are normalized by
/// <see cref="EndpointNormalizer"/>. Endpoints and per-endpoint diff keys are soft-capped (concurrent
/// inserts may overshoot by a few) so hostile or high-cardinality traffic cannot grow memory without bound;
/// rejected diffs are counted.
/// </summary>
public sealed class InMemoryDiffStore : IDiffStore
{
    public const int DefaultMaxEndpoints = 1_000;
    public const int DefaultMaxDiffKeysPerEndpoint = 1_000;

    private readonly ConcurrentDictionary<string, EndpointAggregate> _endpoints = new(StringComparer.Ordinal);
    private readonly int _maxEndpoints;
    private readonly int _maxDiffKeysPerEndpoint;
    private readonly bool _retainExamples;
    private long _rejected;

    public InMemoryDiffStore()
        : this(DefaultMaxEndpoints, DefaultMaxDiffKeysPerEndpoint)
    {
    }

    public InMemoryDiffStore(int maxEndpoints, int maxDiffKeysPerEndpoint)
        : this(maxEndpoints, maxDiffKeysPerEndpoint, retainExamples: false)
    {
    }

    public InMemoryDiffStore(int maxEndpoints, int maxDiffKeysPerEndpoint, bool retainExamples)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEndpoints, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDiffKeysPerEndpoint, 1);
        _maxEndpoints = maxEndpoints;
        _maxDiffKeysPerEndpoint = maxDiffKeysPerEndpoint;
        _retainExamples = retainExamples;
    }

    public void Record(string method, string path, IReadOnlyList<JsonDiff> diffs, DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(diffs);
        if (!_retainExamples)
        {
            // Strip literal values at retention time: paths, kinds and counts are kept,
            // example payloads (which can hold other users' data) never enter the store.
            // ComparisonTruncated markers may keep only a recognized budget enum name on the primary side.
            diffs = diffs.Select(static d => StripExamples(d)).ToList();
        }

        var key = EndpointNormalizer.EndpointKey(method, path);

        if (!_endpoints.TryGetValue(key, out var endpoint))
        {
            if (_endpoints.Count >= _maxEndpoints)
            {
                Interlocked.Add(ref _rejected, Math.Max(diffs.Count, 1));
                return;
            }

            endpoint = _endpoints.GetOrAdd(key, static k => new EndpointAggregate(k));
        }

        endpoint.RecordComparison(diffs.Count(d => d.Kind != DiffKind.ComparisonTruncated));
        foreach (var diff in diffs)
        {
            if (!endpoint.TryRecordDiff(diff, observedAt, _maxDiffKeysPerEndpoint))
            {
                Interlocked.Increment(ref _rejected);
            }
        }
    }

    public DiffStoreSnapshot GetSnapshot()
    {
        var endpoints = _endpoints.Values
            .Select(e => e.Snapshot())
            .OrderByDescending(e => e.TotalDiffs)
            .ThenBy(e => e.Endpoint, StringComparer.Ordinal)
            .ToList();
        return new DiffStoreSnapshot(endpoints, Interlocked.Read(ref _rejected), _retainExamples);
    }

    private static JsonDiff StripExamples(JsonDiff diff)
    {
        if (diff.Kind == DiffKind.ComparisonTruncated)
        {
            var reason = IsRecognizedTruncationReason(diff.PrimaryValue) ? diff.PrimaryValue : null;
            return diff with { PrimaryValue = reason, ShadowValue = null };
        }

        return diff with { PrimaryValue = null, ShadowValue = null };
    }

    private static bool IsRecognizedTruncationReason(string? value) =>
        value is nameof(ComparisonTruncationReason.MaxDiffs)
            or nameof(ComparisonTruncationReason.MaxOutputBytes)
            or nameof(ComparisonTruncationReason.MaxTraversalSteps);

    private sealed class EndpointAggregate(string endpoint)
    {
        private readonly ConcurrentDictionary<(string Path, DiffKind Kind), DiffAggregate> _diffs = new();
        private long _compared;
        private long _withDiffs;
        private long _totalDiffs;

        public void RecordComparison(int diffCount)
        {
            Interlocked.Increment(ref _compared);
            if (diffCount > 0)
            {
                Interlocked.Increment(ref _withDiffs);
                Interlocked.Add(ref _totalDiffs, diffCount);
            }
        }

        public bool TryRecordDiff(JsonDiff diff, DateTimeOffset at, int maxKeys)
        {
            var key = (diff.Path, diff.Kind);
            if (!_diffs.TryGetValue(key, out var aggregate))
            {
                // The truncation marker is exempt from the cap: losing it would make a truncated
                // comparison look complete in the endpoint report.
                if (diff.Kind != DiffKind.ComparisonTruncated && _diffs.Count >= maxKeys)
                {
                    return false;
                }

                aggregate = _diffs.GetOrAdd(key, static _ => new DiffAggregate());
            }

            aggregate.Add(diff, at);
            return true;
        }

        public EndpointSnapshot Snapshot()
        {
            var diffs = _diffs
                .Select(kv => kv.Value.Snapshot(kv.Key.Path, kv.Key.Kind))
                .Where(d => d.Count > 0)
                .OrderByDescending(d => d.Count)
                .ThenBy(d => d.Path, StringComparer.Ordinal)
                .ThenBy(d => d.Kind)
                .ToList();
            return new EndpointSnapshot(
                endpoint,
                Interlocked.Read(ref _compared),
                Interlocked.Read(ref _withDiffs),
                Interlocked.Read(ref _totalDiffs),
                diffs);
        }
    }

    /// <summary>Per-key state; a small lock keeps count, timestamps and example values mutually consistent.</summary>
    private sealed class DiffAggregate
    {
        private readonly object _gate = new();
        private long _count;
        private DateTimeOffset _firstSeen = DateTimeOffset.MaxValue;
        private DateTimeOffset _lastSeen = DateTimeOffset.MinValue;
        private string? _examplePrimary;
        private string? _exampleShadow;

        public void Add(JsonDiff diff, DateTimeOffset at)
        {
            lock (_gate)
            {
                _count++;
                if (at < _firstSeen)
                {
                    _firstSeen = at;
                }

                if (at >= _lastSeen)
                {
                    _lastSeen = at;
                    _examplePrimary = diff.PrimaryValue;
                    _exampleShadow = diff.ShadowValue;
                }
            }
        }

        public DiffAggregateSnapshot Snapshot(string path, DiffKind kind)
        {
            lock (_gate)
            {
                return new DiffAggregateSnapshot(path, kind, _count, _firstSeen, _lastSeen, _examplePrimary, _exampleShadow);
            }
        }
    }
}
