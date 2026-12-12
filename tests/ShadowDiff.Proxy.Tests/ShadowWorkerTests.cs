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
    public async Task Text_plain_shadow_with_json_payload_is_skipped_as_non_json()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "text/plain", null, "42"u8.ToArray()));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(body: "42"), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedNonJson);
        Assert.Equal(0, counters.Completed);
        Assert.Empty(_store.GetSnapshot().Endpoints);
    }

    [Fact]
    public async Task Problem_json_shadow_content_type_is_compared()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "application/problem+json", null, """{"id":2}"""u8.ToArray()));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(body: """{"id":1}"""), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.Completed);
        Assert.Equal(1, counters.TotalDiffs);
        Assert.Equal(0, counters.SkippedNonJson);
    }

    [Fact]
    public async Task Encoded_shadow_body_is_counted_not_diffed()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "application/json", "gzip", new byte[] { 0x1f, 0x8b }));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedNonJson);
        Assert.Equal(0, counters.Completed);
        Assert.Empty(_store.GetSnapshot().Endpoints);
    }

    [Fact]
    public async Task Identity_encoded_shadow_response_is_compared()
    {
        var client = new FakeShadowClient(_ => new ShadowResponse(200, "application/json", "identity", """{"id":1}"""u8.ToArray()));
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(body: """{"id":1}"""), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.Completed);
        Assert.Equal(0, counters.SkippedNonJson);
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

    [Fact]
    public async Task Throwing_client_is_counted_as_failed_and_does_not_throw()
    {
        var worker = CreateWorker(new ThrowingShadowClient());

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().Failed);
        Assert.Equal(0, _metrics.Snapshot().Completed);
    }

    [Fact]
    public async Task Failure_log_names_the_path_but_never_the_query_string()
    {
        // Query strings carry credentials (api keys, signed tokens). The worker's failure
        // log binds the path only: the raw query must never reach a log message.
        var logger = new CapturingLogger<ShadowWorker>();
        var worker = new ShadowWorker(
            _queue, new ThrowingShadowClient(), _store, _metrics,
            DiffRules.Default, _time, logger);
        var job = TestJobs.Get() with { QueryString = "?api_key=SECRET-KEY-123" };

        await worker.ProcessAsync(job, CancellationToken.None);

        Assert.Equal(1, _metrics.Snapshot().Failed);
        var message = Assert.Single(logger.Messages);
        Assert.Contains("/orders/1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-KEY-123", message, StringComparison.Ordinal);
        Assert.DoesNotContain("api_key", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_json_with_json_content_type_is_skipped_not_recorded_and_logs_path_only()
    {
        var logger = new CapturingLogger<ShadowWorker>();
        var client = new FakeShadowClient(_ => TestJobs.Json("{"));
        var worker = new ShadowWorker(_queue, client, _store, _metrics, DiffRules.Default, _time, logger);
        var job = TestJobs.Get("/orders/7", """{"id":7}""") with { QueryString = "?token=SECRET-TOKEN" };

        await worker.ProcessAsync(job, CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedNonJson);
        Assert.Equal(0, counters.Completed);
        Assert.Equal(0, counters.Failed);
        Assert.Empty(_store.GetSnapshot().Endpoints);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Contains("/orders/7", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-TOKEN", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("token", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Throwing_store_counts_failed_once_without_completed_or_truncated_and_worker_survives()
    {
        var logger = new CapturingLogger<ShadowWorker>();
        var store = new ThrowingOnceStore(_store);
        var client = new FakeShadowClient(_ => TestJobs.Json("""{"a":2,"b":2}"""));
        var rules = new DiffRules { MaxDiffs = 1 };
        using var worker = new ShadowWorker(_queue, client, store, _metrics, rules, _time, logger);

        await worker.StartAsync(CancellationToken.None);
        _queue.TryEnqueue(TestJobs.Get("/orders/1", """{"a":1,"b":1}""") with { QueryString = "?api_key=SECRET-456" });
        await WaitUntil(() => _metrics.Snapshot().Failed == 1);

        var afterFailure = _metrics.Snapshot();
        Assert.Equal(1, afterFailure.Failed);
        Assert.Equal(0, afterFailure.Completed);
        Assert.Equal(0, afterFailure.Truncated);
        Assert.Equal(0, afterFailure.TotalDiffs);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("/orders/1", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-456", entry.Message, StringComparison.Ordinal);

        _queue.TryEnqueue(TestJobs.Get("/orders/2", """{"a":2,"b":2}"""));
        await WaitUntil(() => _metrics.Snapshot().Completed == 1);
        await worker.StopAsync(CancellationToken.None);

        Assert.Single(_store.GetSnapshot().Endpoints);
    }

    [Fact]
    public async Task Running_worker_survives_a_failing_job_and_processes_the_next()
    {
        var calls = 0;
        var client = new FakeShadowClient(_ => Interlocked.Increment(ref calls) == 1
            ? throw new HttpRequestException("shadow down")
            : TestJobs.Json("""{"id":1}"""));
        using var worker = CreateWorker(client);

        await worker.StartAsync(CancellationToken.None);
        _queue.TryEnqueue(TestJobs.Get("/orders/1"));
        _queue.TryEnqueue(TestJobs.Get("/orders/2"));
        await WaitUntil(() => _metrics.Snapshot() is { Failed: 1, Completed: 1 });
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(2, client.Received.Count);
        Assert.Equal(0, _queue.Count);
    }

    [Fact]
    public async Task Timed_out_shadow_job_is_counted_failed_and_the_next_job_is_recorded()
    {
        var calls = 0;
        var client = new FakeShadowClient(_ => Interlocked.Increment(ref calls) == 1
            ? throw new TimeoutException("Shadow exchange exceeded ShadowTimeout 00:00:00.2.")
            : TestJobs.Json("""{"id":2}"""));
        using var worker = CreateWorker(client);

        await worker.StartAsync(CancellationToken.None);
        _queue.TryEnqueue(TestJobs.Get("/orders/1"));
        _queue.TryEnqueue(TestJobs.Get("/orders/2", """{"id":2}"""));
        await WaitUntil(() => _metrics.Snapshot() is { Failed: 1, Completed: 1 });
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(2, client.Received.Count);
        var endpoint = Assert.Single(_store.GetSnapshot().Endpoints);
        Assert.Equal(1, endpoint.Compared);
        Assert.Empty(endpoint.Diffs);
    }

    [Fact]
    public async Task Worker_stops_promptly_when_cancelled_while_idle()
    {
        using var worker = CreateWorker(new FakeShadowClient(_ => TestJobs.Json("{}")));

        await worker.StartAsync(CancellationToken.None);
        // .NET 10 BackgroundService schedules ExecuteAsync via Task.Run; process one job so the loop
        // is guaranteed to be running and parked on ReadAllAsync before StopAsync cancels it.
        _queue.TryEnqueue(TestJobs.Get("/health"));
        await WaitUntil(() => _metrics.Snapshot().Completed == 1);
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Cancellation_during_a_shadow_call_propagates_instead_of_counting_failure()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var worker = CreateWorker(new CancellationAwareClient());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.ProcessAsync(TestJobs.Get(), cts.Token));
        Assert.Equal(0, _metrics.Snapshot().Failed);
    }

    private static (ShadowJob Job, FakeShadowClient Client) BodyCase(string bodyCase, int primaryStatus, int shadowStatus) =>
        bodyCase switch
        {
            "shadow-oversize" => (
                TestJobs.Get(status: primaryStatus),
                new FakeShadowClient(_ => new ShadowResponse(
                    shadowStatus, "application/json", null, ReadOnlyMemory<byte>.Empty, BodyTooLarge: true))),
            "primary-not-json" => (
                TestJobs.StatusOnly(PrimaryBodyState.NotJson, primaryStatus),
                new FakeShadowClient(_ => TestJobs.Json("""{"id":1}""", shadowStatus))),
            "primary-too-large" => (
                TestJobs.StatusOnly(PrimaryBodyState.TooLarge, primaryStatus),
                new FakeShadowClient(_ => TestJobs.Json("""{"id":1}""", shadowStatus))),
            _ => throw new ArgumentOutOfRangeException(nameof(bodyCase), bodyCase, null),
        };

    [Fact]
    public async Task Status_mismatch_is_recorded_when_the_shadow_body_read_failed()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("", 500) with { BodyReadFailed = true });
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(0, counters.Failed);
        Assert.Equal(1, counters.Completed);
        Assert.Equal(1, counters.TotalDiffs);
        var endpoint = Assert.Single(_store.GetSnapshot().Endpoints);
        Assert.Contains(endpoint.Diffs, d => d.Path == "$" && d.Kind == DiffKind.ValueMismatch
            && d.ExamplePrimary == "HTTP 200" && d.ExampleShadow == "HTTP 500");
    }

    [Fact]
    public async Task Equal_status_with_a_failed_shadow_body_read_counts_failed_and_records_nothing()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("") with { BodyReadFailed = true });
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.Get(), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.Failed);
        Assert.Equal(0, counters.Completed);
        Assert.Empty(_store.GetSnapshot().Endpoints);
    }

    [Fact]
    public async Task NotJson_status_only_job_with_a_failed_shadow_body_read_counts_the_skip_not_a_failure()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("") with { BodyReadFailed = true });
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.StatusOnly(PrimaryBodyState.NotJson), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedNonJson);
        Assert.Equal(0, counters.Failed);
    }

    [Fact]
    public async Task TooLarge_status_only_job_with_a_failed_shadow_body_read_counts_the_skip_not_a_failure()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("") with { BodyReadFailed = true });
        var worker = CreateWorker(client);

        await worker.ProcessAsync(TestJobs.StatusOnly(PrimaryBodyState.TooLarge), CancellationToken.None);

        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedOversize);
        Assert.Equal(0, counters.Failed);
    }

    private ShadowWorker CreateWorker(IShadowClient client, DiffRules? rules = null) =>
        new(_queue, client, _store, _metrics, rules ?? DiffRules.Default, _time, NullLogger<ShadowWorker>.Instance);

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not met within 10 s.");
            await Task.Delay(10);
        }
    }

    private sealed class ThrowingShadowClient : IShadowClient
    {
        public Task<ShadowResponse> SendAsync(ShadowJob job, CancellationToken cancellationToken) =>
            throw new TaskCanceledException("Simulated HttpClient timeout.");
    }

    private sealed class CancellationAwareClient : IShadowClient
    {
        public async Task<ShadowResponse> SendAsync(ShadowJob job, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class ThrowingOnceStore(IDiffStore inner) : IDiffStore
    {
        private int _calls;

        public void Record(string method, string path, IReadOnlyList<JsonDiff> diffs, DateTimeOffset observedAt)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                throw new InvalidOperationException("Simulated store failure.");
            }

            inner.Record(method, path, diffs, observedAt);
        }

        public DiffStoreSnapshot GetSnapshot() => inner.GetSnapshot();
    }
}
