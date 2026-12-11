using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Shadowing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Tests;

public class ShadowWorkerTests
{
    private readonly ShadowMetrics _metrics = new();
    private readonly InMemoryDiffStore _store = new(
        InMemoryDiffStore.DefaultMaxEndpoints, InMemoryDiffStore.DefaultMaxDiffKeysPerEndpoint, retainExamples: true);
    private readonly FakeTimeProvider _time = new(TestJobs.Epoch);
    private readonly ShadowQueue _queue;

    public ShadowWorkerTests() => _queue = new ShadowQueue(100, _metrics);

    [Fact]
    public async Task Records_diffs_and_completion_for_drifting_shadow()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("""{"id":1,"total":43,"couponCode":""}"""));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get("/orders/1", """{"id":1,"total":42.75,"couponCode":null}"""), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.Completed);
        Assert.Equal(2, counters.TotalDiffs);
        var endpoint = Assert.Single(_store.GetSnapshot().Endpoints);
        Assert.Equal("GET /orders/{id}", endpoint.Endpoint);
        Assert.Contains(endpoint.Diffs, d => d.Path == "$.total" && d.Kind == DiffKind.ValueMismatch && d.ExampleShadow == "43");
        Assert.Contains(endpoint.Diffs, d => d.Path == "$.couponCode" && d.Kind == DiffKind.NullMismatch);
    }

    [Fact]
    public async Task Ignored_noise_paths_do_not_produce_diffs()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("""{"id":1,"meta":{"timestamp":"b"}}"""));
        var worker = CreateWorker(client, DiffRules.Create(ignoredPaths: ["$.meta.timestamp"]));

        await worker.ProcessAsync(TestJobs.Get(body: """{"id":1,"meta":{"timestamp":"a"}}"""), CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().Completed);
        Assert.Equal(0, _metrics.Snapshot().TotalDiffs);
        var endpoint = Assert.Single(_store.GetSnapshot().Endpoints);
        Assert.Equal(1, endpoint.Compared);
        Assert.Empty(endpoint.Diffs);
    }

    [Fact]
    public async Task Status_mismatch_is_a_single_root_diff_and_bodies_are_not_compared()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("""{"error":"boom"}""", status: 500));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(body: """{"id":1}"""), CancellationToken.None);

        var diff = Assert.Single(Assert.Single(_store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal("$", diff.Path);
        Assert.Equal(DiffKind.ValueMismatch, diff.Kind);
        Assert.Equal("HTTP 200", diff.ExamplePrimary);
        Assert.Equal("HTTP 500", diff.ExampleShadow);
        Assert.Equal(1, _metrics.Snapshot().TotalDiffs);
    }

    [Fact]
    public async Task Non_json_shadow_body_is_counted_not_diffed()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "text/html", null, "<html>"u8.ToArray()));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().SkippedNonJson);
        Assert.Equal(0, _metrics.Snapshot().Completed);
        Assert.Empty(_store.GetSnapshot().Endpoints);
    }

    [Fact]
    public async Task Encoded_shadow_body_is_counted_not_diffed()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "application/json", "gzip", new byte[] { 0x1f, 0x8b }));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().SkippedNonJson);
    }

    [Fact]
    public async Task Oversize_shadow_body_is_counted_not_diffed()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "application/json", null, ReadOnlyMemory<byte>.Empty, BodyTooLarge: true));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().SkippedOversize);
        Assert.Empty(_store.GetSnapshot().Endpoints);
    }

    [Theory]
    [InlineData("shadow-oversize")]
    [InlineData("primary-not-json")]
    [InlineData("primary-too-large")]
    public async Task Status_mismatch_is_recorded_and_completed_whatever_the_body_state(string bodyCase)
    {
        var (job, client) = BodyCase(bodyCase, primaryStatus: 200, shadowStatus: 500);
        var worker = CreateWorker(client);

        await worker.ProcessAsync(job, CancellationToken.None);

        var diff = Assert.Single(Assert.Single(_store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal(("$", DiffKind.ValueMismatch), (diff.Path, diff.Kind));
        Assert.Equal("HTTP 200", diff.ExamplePrimary);
        Assert.Equal("HTTP 500", diff.ExampleShadow);
        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.Completed);
        Assert.Equal(1, counters.TotalDiffs);
        Assert.Equal(0, counters.SkippedOversize);
        Assert.Equal(0, counters.SkippedNonJson);
    }

    [Theory]
    [InlineData("shadow-oversize", 1, 0)]
    [InlineData("primary-not-json", 0, 1)]
    [InlineData("primary-too-large", 1, 0)]
    public async Task Equal_status_with_uncomparable_body_is_skipped_with_the_matching_counter(
        string bodyCase, int expectedOversize, int expectedNonJson)
    {
        var (job, client) = BodyCase(bodyCase, primaryStatus: 200, shadowStatus: 200);
        var worker = CreateWorker(client);

        await worker.ProcessAsync(job, CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(expectedOversize, counters.SkippedOversize);
        Assert.Equal(expectedNonJson, counters.SkippedNonJson);
        Assert.Equal(0, counters.Completed);
        Assert.Equal(0, counters.Failed);
        Assert.Empty(_store.GetSnapshot().Endpoints);
    }

    [Fact]
    public async Task Empty_bodies_with_equal_status_compare_equal()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(204, null, null, ReadOnlyMemory<byte>.Empty));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(body: "", status: 204), CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().Completed);
        Assert.Equal(0, _metrics.Snapshot().TotalDiffs);
    }

    [Fact]
    public async Task Comparison_over_budget_is_recorded_as_an_explicit_truncated_outcome()
    {
        static string Body(int value) =>
            "{" + string.Join(",", Enumerable.Range(0, 50).Select(i => $"\"k{i}\":{value}")) + "}";
        var client = new FakeShadowClient(_ => TestJobs.Json(Body(2)));
        var worker = CreateWorker(client, new DiffRules { MaxDiffs = 10 });

        await worker.ProcessAsync(TestJobs.Get(body: Body(1)), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.Truncated);
        Assert.Equal(0, counters.Completed);
        Assert.Equal(0, counters.Failed);
        Assert.Equal(10, counters.TotalDiffs);
        var endpoint = Assert.Single(_store.GetSnapshot().Endpoints);
        Assert.Equal(1, endpoint.Compared);
        Assert.Contains(endpoint.Diffs, d => d.Path == "$" && d.Kind == DiffKind.ComparisonTruncated);
        Assert.Equal(11, endpoint.Diffs.Count);
    }

    [Fact]
    public async Task Sensitive_child_inside_a_missing_parent_is_redacted_in_the_retained_example()
    {
        const string secret = "alice@example.com";
        var client = new FakeShadowClient(_ => TestJobs.Json("""{"id":1}"""));
        var worker = CreateWorker(client, DiffRules.Create(ignoredPaths: ["$.user.email"]));

        await worker.ProcessAsync(TestJobs.Get(body: $$$"""{"id":1,"user":{"name":"Alice","email":"{{{secret}}}"}}"""), CancellationToken.None);

        var diff = Assert.Single(Assert.Single(_store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal(("$.user", DiffKind.MissingInShadow), (diff.Path, diff.Kind));
        Assert.Equal("""{"name":"Alice","email":"[REDACTED]"}""", diff.ExamplePrimary);
        Assert.DoesNotContain(secret, diff.ExamplePrimary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_store_keeps_no_examples_from_either_response()
    {
        var store = new InMemoryDiffStore();
        var worker = new ShadowWorker(
            _queue, new FakeShadowClient(_ => TestJobs.Json("""{"email":"bob@example.com"}""")), store, _metrics,
            DiffRules.Default, _time, NullLogger<ShadowWorker>.Instance);

        await worker.ProcessAsync(TestJobs.Get(body: """{"email":"alice@example.com"}"""), CancellationToken.None);

        var diff = Assert.Single(Assert.Single(store.GetSnapshot().Endpoints).Diffs);
        Assert.Equal("$.email", diff.Path);
        Assert.Null(diff.ExamplePrimary);
        Assert.Null(diff.ExampleShadow);
    }

