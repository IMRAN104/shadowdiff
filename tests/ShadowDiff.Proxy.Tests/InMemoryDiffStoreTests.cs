using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Tests;

public class InMemoryDiffStoreTests
{
    private static readonly DateTimeOffset T0 = TestJobs.Epoch;

    [Fact]
    public void Requests_to_different_ids_aggregate_under_one_endpoint()
    {
        var store = RetainingStore();

        store.Record("GET", "/orders/1", [Total("42.75", "43")], T0);
        store.Record("GET", "/orders/2", [Total("10.50", "11")], T0.AddSeconds(5));
        store.Record("get", "/orders/3", [], T0.AddSeconds(10));

        var endpoint = Assert.Single(store.GetSnapshot().Endpoints);
        Assert.Equal("GET /orders/{id}", endpoint.Endpoint);
        Assert.Equal(3, endpoint.Compared);
        Assert.Equal(2, endpoint.WithDiffs);
        Assert.Equal(2, endpoint.TotalDiffs);

        var diff = Assert.Single(endpoint.Diffs);
        Assert.Equal("$.total", diff.Path);
        Assert.Equal(2, diff.Count);
        Assert.Equal(T0, diff.FirstSeen);
        Assert.Equal(T0.AddSeconds(5), diff.LastSeen);
        Assert.Equal("10.50", diff.ExamplePrimary); // latest example wins
        Assert.Equal("11", diff.ExampleShadow);
    }

    [Fact]
    public void Truncation_marker_is_admitted_even_when_the_diff_key_cap_is_full()
    {
        var store = new InMemoryDiffStore(10, 1); // one diff key per endpoint

        store.Record("GET", "/a", [Total("1", "2")], T0);
        store.Record("GET", "/a", [new JsonDiff("$", DiffKind.ComparisonTruncated, "MaxDiffs", null)], T0);

        var endpoint = Assert.Single(store.GetSnapshot().Endpoints);
        Assert.Contains(endpoint.Diffs, d => d.Kind == DiffKind.ComparisonTruncated);
    }

    [Fact]
    public void Examples_are_not_retained_by_default()
    {
        var store = new InMemoryDiffStore();

        store.Record("GET", "/users/1", [new JsonDiff("$.email", DiffKind.ValueMismatch, "\"alice@example.com\"", "\"bob@example.com\"")], T0);

        var snapshot = store.GetSnapshot();
        Assert.False(snapshot.ExamplesRetained);
        var diff = Assert.Single(Assert.Single(snapshot.Endpoints).Diffs);
        Assert.Equal(("$.email", DiffKind.ValueMismatch, 1L), (diff.Path, diff.Kind, diff.Count)); // aggregation unaffected
        Assert.Null(diff.ExamplePrimary);
        Assert.Null(diff.ExampleShadow);
    }

    [Theory]
    [InlineData(nameof(ComparisonTruncationReason.MaxDiffs))]
    [InlineData(nameof(ComparisonTruncationReason.MaxOutputBytes))]
    [InlineData(nameof(ComparisonTruncationReason.MaxTraversalSteps))]
    public void Truncation_marker_preserves_recognized_budget_reason_and_strips_shadow_when_examples_are_off(string reason)
    {
        var store = new InMemoryDiffStore();

        store.Record("GET", "/orders/1", [
            new JsonDiff("$.email", DiffKind.ValueMismatch, "\"alice@example.com\"", "\"bob@example.com\""),
            new JsonDiff("$", DiffKind.ComparisonTruncated, reason, "\"secret-shadow\""),
        ], T0);

        var diffs = Assert.Single(store.GetSnapshot().Endpoints).Diffs;
        var valueDiff = Assert.Single(diffs, d => d.Kind == DiffKind.ValueMismatch);
        Assert.Null(valueDiff.ExamplePrimary);
        Assert.Null(valueDiff.ExampleShadow);

        var marker = Assert.Single(diffs, d => d.Kind == DiffKind.ComparisonTruncated);
        Assert.Equal(reason, marker.ExamplePrimary);
        Assert.Null(marker.ExampleShadow);
    }

    [Theory]
    [InlineData("\"alice@example.com\"")]
    [InlineData(nameof(ComparisonTruncationReason.None))]
    [InlineData("maxdiffs")]
    [InlineData("")]
    [InlineData(null)]
    public void Truncation_marker_strips_unrecognized_primary_and_shadow_values_when_examples_are_off(string? forgedPrimary)
    {
        var store = new InMemoryDiffStore();

        store.Record("GET", "/orders/1", [
            new JsonDiff("$", DiffKind.ComparisonTruncated, forgedPrimary, "\"secret-shadow\""),
        ], T0);

        var marker = Assert.Single(Assert.Single(store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal(DiffKind.ComparisonTruncated, marker.Kind);
        Assert.Null(marker.ExamplePrimary);
        Assert.Null(marker.ExampleShadow);
    }

    [Fact]
    public void Examples_are_retained_only_when_enabled()
    {
        var store = RetainingStore();

        store.Record("GET", "/users/1", [Total("1", "2")], T0);

        var snapshot = store.GetSnapshot();
        Assert.True(snapshot.ExamplesRetained);
        var diff = Assert.Single(Assert.Single(snapshot.Endpoints).Diffs);
        Assert.Equal(("1", "2"), (diff.ExamplePrimary, diff.ExampleShadow));
    }

    [Fact]
    public void Same_path_with_different_kinds_is_tracked_separately()
    {
        var store = new InMemoryDiffStore();

        store.Record("GET", "/x", [new JsonDiff("$.a", DiffKind.ValueMismatch, "1", "2")], T0);
        store.Record("GET", "/x", [new JsonDiff("$.a", DiffKind.TypeMismatch, "1", "\"1\"")], T0);

        var diffs = Assert.Single(store.GetSnapshot().Endpoints).Diffs;
        Assert.Equal(
            [
                ("$.a", DiffKind.ValueMismatch, 1L),
                ("$.a", DiffKind.TypeMismatch, 1L),
            ],
            diffs.Select(d => (d.Path, d.Kind, d.Count)));
    }

    [Fact]
    public void Methods_are_separate_endpoints_and_most_drift_sorts_first()
    {
        var store = new InMemoryDiffStore();

        store.Record("GET", "/users", [Total("1", "2"), new JsonDiff("$[0].id", DiffKind.ValueMismatch, "1", "3")], T0);
        store.Record("HEAD", "/users", [], T0);
        store.Record("GET", "/health", [], T0);

        var endpoints = store.GetSnapshot().Endpoints;
        Assert.Equal(["GET /users", "GET /health", "HEAD /users"], endpoints.Select(e => e.Endpoint));
    }

    [Fact]
    public void Out_of_order_timestamps_keep_first_and_last_correct()
    {
        var store = RetainingStore();

        store.Record("GET", "/a", [Total("1", "2")], T0.AddMinutes(1));
        store.Record("GET", "/a", [Total("3", "4")], T0);

        var diff = Assert.Single(Assert.Single(store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal(T0, diff.FirstSeen);
        Assert.Equal(T0.AddMinutes(1), diff.LastSeen);
        Assert.Equal("1", diff.ExamplePrimary);
    }

    [Fact]
    public void Endpoint_cap_rejects_new_endpoints_and_counts_them()
    {
        var store = new InMemoryDiffStore(maxEndpoints: 2, maxDiffKeysPerEndpoint: 10);

        store.Record("GET", "/a", [Total("1", "2")], T0);
        store.Record("GET", "/b", [], T0);
        store.Record("GET", "/c", [Total("1", "2")], T0);
        store.Record("GET", "/a", [Total("1", "2")], T0); // existing endpoint still accepted

        var snapshot = store.GetSnapshot();
        Assert.Equal(2, snapshot.Endpoints.Count);
        Assert.Equal(1, snapshot.RejectedRecords);
        Assert.Equal(2, snapshot.Endpoints.Single(e => e.Endpoint == "GET /a").Diffs[0].Count);
    }

    [Fact]
    public void Endpoint_cap_rejection_counts_every_unstored_diff_including_the_marker()
    {
        // RejectedRecords means "diffs not stored" (IDiffStore): when a whole record is
        // refused at the endpoint cap, its truncation marker was not stored either, so it
        // counts — unlike TotalDiffs, which counts observed real diffs only.
        var store = new InMemoryDiffStore(maxEndpoints: 1, maxDiffKeysPerEndpoint: 10);

        store.Record("GET", "/a", [Total("1", "2")], T0);
        store.Record("GET", "/b",
            [Total("1", "2"), new JsonDiff("$", DiffKind.ComparisonTruncated, "MaxDiffs", null)], T0);

        Assert.Equal(2, store.GetSnapshot().RejectedRecords);
    }

    [Fact]
    public void Diff_key_cap_rejects_new_keys_per_endpoint()
    {
        var store = new InMemoryDiffStore(maxEndpoints: 10, maxDiffKeysPerEndpoint: 2);
        var diffs = Enumerable.Range(0, 5).Select(i => new JsonDiff($"$[{i}]", DiffKind.ValueMismatch, "1", "2")).ToList();

        store.Record("GET", "/users", diffs, T0);

        var snapshot = store.GetSnapshot();
        Assert.Equal(2, snapshot.Endpoints[0].Diffs.Count);
        Assert.Equal(5, snapshot.Endpoints[0].TotalDiffs);
        Assert.Equal(3, snapshot.RejectedRecords);
    }

    [Fact]
    public async Task Concurrent_records_are_all_counted()
    {
        var store = new InMemoryDiffStore();
        const int perTask = 2_000;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < perTask; i++)
            {
                store.Record("GET", $"/orders/{i}", [Total("1", "2")], T0.AddTicks(i));
            }
        })));

        var endpoint = Assert.Single(store.GetSnapshot().Endpoints);
        Assert.Equal(8 * perTask, endpoint.Compared);
        Assert.Equal(8 * perTask, Assert.Single(endpoint.Diffs).Count);
    }

    [Fact]
    public void A_clean_comparison_still_creates_its_endpoint_with_zero_diffs()
    {
        // A compared-but-identical exchange is evidence the endpoint was shadowed: it
        // counts as a comparison with no diffs, not as absence of the endpoint.
        var store = RetainingStore();

        store.Record("GET", "/orders/1", [], T0);

        var snapshot = store.GetSnapshot();
        var endpoint = Assert.Single(snapshot.Endpoints);
        Assert.Equal("GET /orders/{id}", endpoint.Endpoint);
        Assert.Equal(1, endpoint.Compared);
        Assert.Equal(0, endpoint.WithDiffs);
        Assert.Equal(0, endpoint.TotalDiffs);
        Assert.Empty(endpoint.Diffs);
        Assert.Equal(0, snapshot.RejectedRecords);
    }

    [Fact]
    public void A_snapshot_is_isolated_from_records_that_arrive_afterwards()
    {
        var store = RetainingStore();
        store.Record("GET", "/orders/1", [Total("1", "2")], T0);
        var before = store.GetSnapshot();

        store.Record("GET", "/orders/1", [Total("1", "2")], T0.AddSeconds(1));
        store.Record("GET", "/orders/1", [], T0.AddSeconds(2));

        var endpointBefore = Assert.Single(before.Endpoints);
        Assert.Equal(1, endpointBefore.Compared);
        Assert.Equal(1, endpointBefore.TotalDiffs);
        var diffBefore = Assert.Single(endpointBefore.Diffs);
        Assert.Equal(1, diffBefore.Count);
        Assert.Equal(T0, diffBefore.LastSeen);

        var endpointAfter = Assert.Single(store.GetSnapshot().Endpoints);
        Assert.Equal(3, endpointAfter.Compared);
        Assert.Equal(2, Assert.Single(endpointAfter.Diffs).Count);
    }

    [Fact]
    public async Task Concurrent_snapshots_never_expose_zero_count_aggregates()
    {
        var store = new InMemoryDiffStore(maxEndpoints: 100, maxDiffKeysPerEndpoint: 1000);
        using var cts = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                store.Record("GET", "/orders/1", [new JsonDiff($"$.f{i}", DiffKind.ValueMismatch, "1", "2")], T0.AddSeconds(i));
            }
        });
        var reader = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                foreach (var endpoint in store.GetSnapshot().Endpoints)
                {
                    foreach (var diff in endpoint.Diffs)
                    {
                        Assert.True(diff.Count > 0, $"Saw zero-count aggregate for {diff.Path}");
                        Assert.True(diff.FirstSeen > DateTimeOffset.MinValue);
                        Assert.True(diff.LastSeen < DateTimeOffset.MaxValue);
                        Assert.True(diff.FirstSeen <= diff.LastSeen);
                    }
                }
            }
        });

        await writer;
        await cts.CancelAsync();
        await reader;
    }

    [Fact]
    public void Constructor_and_record_guard_invalid_arguments_and_equal_timestamp_updates_latest_example()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryDiffStore(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryDiffStore(10, 0));

        var store = RetainingStore();
        Assert.Throws<ArgumentNullException>(() => store.Record("GET", "/a", null!, T0));

        store.Record("GET", "/a", [Total("1", "2")], T0);
        store.Record("GET", "/a", [Total("3", "4")], T0);

        var diff = Assert.Single(Assert.Single(store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal(2, diff.Count);
        Assert.Equal("3", diff.ExamplePrimary);
        Assert.Equal("4", diff.ExampleShadow);
    }

    private static JsonDiff Total(string primary, string shadow) => new("$.total", DiffKind.ValueMismatch, primary, shadow);

    private static InMemoryDiffStore RetainingStore() =>
        new(InMemoryDiffStore.DefaultMaxEndpoints, InMemoryDiffStore.DefaultMaxDiffKeysPerEndpoint, retainExamples: true);
}

public class EndpointNormalizerTests
{
    [Theory]
    [InlineData("/orders/1", "/orders/{id}")]
    [InlineData("/orders/123456/items/7", "/orders/{id}/items/{id}")]
    [InlineData("/users/3f2504e0-4f89-11d3-9a0c-0305e82c3301", "/users/{id}")]
    [InlineData("/users/3F2504E04F8911D39A0C0305E82C3301", "/users/{id}")]
    [InlineData("/users", "/users")]
    [InlineData("/users/", "/users")]
    [InlineData("/v2/orders", "/v2/orders")]
    [InlineData("/orders/abc", "/orders/abc")]
    [InlineData("/", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    [InlineData("orders/1", "/orders/{id}")]
    public void Normalizes_identifier_segments(string? path, string expected)
    {
        Assert.Equal(expected, EndpointNormalizer.NormalizePath(path));
    }

    [Fact]
    public void Endpoint_key_upper_cases_the_method()
    {
        Assert.Equal("GET /orders/{id}", EndpointNormalizer.EndpointKey("get", "/orders/9"));
    }
}
