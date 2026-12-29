using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Dashboard;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Tests;

public class DashboardTests
{
    // Mirrors the app's HTTP JSON settings (web defaults + string enums).
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly ShadowCounters ZeroCounters = new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    [Fact]
    public void Renders_counters_and_html_encoded_values_without_traffic_in_scripts()
    {
        var stats = Stats(store =>
            store.Record("GET", "/search/<script>", [new JsonDiff("$.name", DiffKind.ValueMismatch, "\"<b>x</b>\"", "\"y\"")], TestJobs.Epoch));

        var html = DashboardRenderer.Render(stats);

        Assert.DoesNotContain("<b>x</b>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("ValueMismatch", html, StringComparison.Ordinal);
        Assert.Contains("2024-01-01 00:00:00 UTC", html, StringComparison.Ordinal);
        Assert.Contains("<time class=\"numeric\" lang=\"en\" dir=\"ltr\" datetime=\"2024-01-01T00:00:00Z\">2024-01-01 00:00:00 UTC</time>", html, StringComparison.Ordinal);

        // Traffic cannot introduce executable markup: the only scripts are the two static constants.
        var scripts = ScriptBodies(html);
        Assert.Equal(2, scripts.Count);
        Assert.Equal(DashboardScript.Bootstrap, scripts[0]);
        Assert.Equal(DashboardScript.Main, scripts[1]);
        Assert.Equal(2, CountOccurrences(html, "<script"));
        Assert.DoesNotContain("on" + "error=", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Withheld_examples_are_labelled_not_retained_and_stats_say_so()
    {
        var stats = Stats(
            store => store.Record("GET", "/users/1", [new JsonDiff("$.email", DiffKind.ValueMismatch, "\"alice@example.com\"", "\"b\"")], TestJobs.Epoch),
            retainExamples: false);

        var html = DashboardRenderer.Render(stats);

        Assert.False(stats.ExamplesRetained);
        Assert.DoesNotContain("alice@example.com", html, StringComparison.Ordinal);
        Assert.Contains("(not retained)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(absent)", html, StringComparison.Ordinal);
        Assert.Contains("Examples off", html, StringComparison.Ordinal);
        Assert.Contains("Response values are not retained. Paths, difference types and counts remain available.", html, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(stats, WebJson));
        Assert.False(doc.RootElement.GetProperty("examplesRetained").GetBoolean());
    }

    [Fact]
    public void Renders_empty_state()
    {
        var html = DashboardRenderer.Render(Stats(_ => { }));

        Assert.Contains("No comparisons yet.", html, StringComparison.Ordinal);
        Assert.Contains("Send a request through the proxy to compare your legacy API with its rewrite.", html, StringComparison.Ordinal);
        Assert.Contains("class=\"auto-claim\"", html, StringComparison.Ordinal);
        Assert.Contains("No endpoints yet", html, StringComparison.Ordinal);
        Assert.Contains("Pipeline health", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Shadow jobs have failed", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_state_with_failures_uses_failure_copy()
    {
        var html = DashboardRenderer.Render(Direct(counters: ZeroCounters with { Failed = 3 }));

        Assert.Contains("Shadow jobs have failed before comparison results could be recorded. Check the rewrite service and proxy logs.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Results will appear here automatically.", html, StringComparison.Ordinal);
        Assert.Contains("stat-value numeric tone-danger\">3<", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Zero_comparisons_never_claim_success()
    {
        var html = DashboardRenderer.Render(Direct());

        Assert.DoesNotContain("badge badge-success", html, StringComparison.Ordinal);
        Assert.DoesNotContain("banner banner-success", html, StringComparison.Ordinal);
        Assert.DoesNotContain("No drift", html, StringComparison.Ordinal);
        Assert.DoesNotContain("tone-", BodyBetween(html, "<dl class=\"summary-grid\">", "</dl>"), StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_no_drift_for_clean_endpoint()
    {
        var html = DashboardRenderer.Render(Stats(store => store.Record("GET", "/health", [], TestJobs.Epoch)));

        Assert.Contains("GET /health", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"method\" lang=\"en\" dir=\"ltr\">GET</span> <span class=\"endpoint-path\" lang=\"en\" dir=\"ltr\">/health</span>", html, StringComparison.Ordinal);
        Assert.Contains("No drift.", html, StringComparison.Ordinal);
        Assert.Contains("banner banner-success", html, StringComparison.Ordinal);
        Assert.Contains("All recorded comparisons matched under the configured rules.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Endpoint_without_valid_method_renders_whole_string()
    {
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("get/odd path", 1, 0, 0, [])]));

        Assert.Contains("<span class=\"endpoint-path\" lang=\"en\" dir=\"ltr\">get/odd path</span>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"method\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Retained_examples_label_missing_side_as_absent()
    {
        var html = DashboardRenderer.Render(Stats(
            store => store.Record("GET", "/orders/1", [new JsonDiff("$.discount", DiffKind.MissingInShadow, "5", null)], TestJobs.Epoch),
            retainExamples: true));

        Assert.Contains("<code class=\"example example-missing\" lang=\"en\" dir=\"ltr\">(absent)</code>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(not retained)", html, StringComparison.Ordinal);
        Assert.Contains("Examples on", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Differences_use_semantic_table_with_responsive_wrapper_and_viewport_meta()
    {
        var html = DashboardRenderer.Render(Stats(store =>
            store.Record("GET", "/orders/1", [new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43")], TestJobs.Epoch)));

        Assert.Contains("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">", normalized, StringComparison.Ordinal);
        Assert.Contains(".table-wrap { overflow-x: auto;", normalized, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(normalized, "<table>"));
        Assert.Equal(2, CountOccurrences(normalized, "<div class=\"table-wrap\">\n<table>"));
        Assert.Equal(2, CountOccurrences(normalized, "</table>\n</div>"));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    [Fact]
    public void Stats_serialize_with_counters_queue_and_endpoint_diffs()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(10, metrics);
        queue.TryEnqueue(TestJobs.Get());
        metrics.Dropped();
        metrics.SkippedNonIdempotent();
        metrics.SkippedOversize();
        metrics.SkippedNonJson();
        metrics.Completed(2);
        metrics.Truncated(3);
        metrics.Failed();

        var store = new InMemoryDiffStore(maxEndpoints: 1, maxDiffKeysPerEndpoint: 10, retainExamples: true);
        store.Record("GET", "/orders/1", [new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43")], TestJobs.Epoch);
        store.Record("GET", "/overflow", [new JsonDiff("$.x", DiffKind.ValueMismatch, "1", "2")], TestJobs.Epoch);

        var stats = ShadowDiffStats.Create(metrics, queue, store, new FakeTimeProvider(TestJobs.Epoch));
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(stats, WebJson));
        var root = doc.RootElement;

        Assert.Equal(TestJobs.Epoch, root.GetProperty("generatedAt").GetDateTimeOffset());
        Assert.Equal(1, root.GetProperty("rejectedRecords").GetInt64());
        Assert.True(root.GetProperty("examplesRetained").GetBoolean());

        var counters = root.GetProperty("counters");
        Assert.Equal(1, counters.GetProperty("shadowJobsEnqueued").GetInt64());
        Assert.Equal(1, counters.GetProperty("dropped").GetInt64());
        Assert.Equal(1, counters.GetProperty("skippedNonIdempotent").GetInt64());
        Assert.Equal(1, counters.GetProperty("skippedOversize").GetInt64());
        Assert.Equal(1, counters.GetProperty("skippedNonJson").GetInt64());
        Assert.Equal(1, counters.GetProperty("completed").GetInt64());
        Assert.Equal(1, counters.GetProperty("truncated").GetInt64());
        Assert.Equal(1, counters.GetProperty("failed").GetInt64());
        Assert.Equal(5, counters.GetProperty("totalDiffs").GetInt64());

        var queueJson = root.GetProperty("queue");
        Assert.Equal(1, queueJson.GetProperty("depth").GetInt32());
        Assert.Equal(10, queueJson.GetProperty("capacity").GetInt32());

        var endpoint = Assert.Single(root.GetProperty("endpoints").EnumerateArray());
        Assert.Equal("GET /orders/{id}", endpoint.GetProperty("endpoint").GetString());
        Assert.Equal(1, endpoint.GetProperty("compared").GetInt64());
        Assert.Equal(1, endpoint.GetProperty("withDiffs").GetInt64());
        Assert.Equal(1, endpoint.GetProperty("totalDiffs").GetInt64());

        var diff = Assert.Single(endpoint.GetProperty("diffs").EnumerateArray());
        Assert.Equal("$.total", diff.GetProperty("path").GetString());
        Assert.Equal("ValueMismatch", diff.GetProperty("kind").GetString());
        Assert.Equal(1, diff.GetProperty("count").GetInt64());
        Assert.Equal(TestJobs.Epoch, diff.GetProperty("firstSeen").GetDateTimeOffset());
        Assert.Equal(TestJobs.Epoch, diff.GetProperty("lastSeen").GetDateTimeOffset());
        Assert.Equal("42.75", diff.GetProperty("examplePrimary").GetString());
        Assert.Equal("43", diff.GetProperty("exampleShadow").GetString());
    }

    private static ShadowDiffStats Stats(Action<InMemoryDiffStore> seed, bool retainExamples = true)
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(10, metrics);
        queue.TryEnqueue(TestJobs.Get());
        var store = new InMemoryDiffStore(
            InMemoryDiffStore.DefaultMaxEndpoints, InMemoryDiffStore.DefaultMaxDiffKeysPerEndpoint, retainExamples);
        seed(store);
        return ShadowDiffStats.Create(metrics, queue, store, new FakeTimeProvider(TestJobs.Epoch));
    }
}
