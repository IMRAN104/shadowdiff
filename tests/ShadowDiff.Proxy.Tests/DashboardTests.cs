using System.Text.Json;
using System.Text.Json.Serialization;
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

    [Fact]
    public void Renders_auto_refresh_counters_and_html_encoded_values()
    {
        var stats = Stats(store =>
            store.Record("GET", "/search/<script>", [new JsonDiff("$.name", DiffKind.ValueMismatch, "\"<b>x</b>\"", "\"y\"")], TestJobs.Epoch));

        var html = DashboardRenderer.Render(stats);

        Assert.Contains("<meta http-equiv=\"refresh\" content=\"5\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>x</b>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("ValueMismatch", html, StringComparison.Ordinal);
        Assert.Contains("2024-01-01 00:00:00 UTC", html, StringComparison.Ordinal);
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
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(stats, WebJson));
        Assert.False(doc.RootElement.GetProperty("examplesRetained").GetBoolean());
    }

    [Fact]
    public void Renders_empty_state()
    {
        Assert.Contains("No comparisons yet.", DashboardRenderer.Render(Stats(_ => { })), StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_no_drift_for_clean_endpoint()
    {
        var html = DashboardRenderer.Render(Stats(store => store.Record("GET", "/health", [], TestJobs.Epoch)));

        Assert.Contains("GET /health", html, StringComparison.Ordinal);
        Assert.Contains("No drift.", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Retained_examples_label_missing_side_as_absent()
    {
        var html = DashboardRenderer.Render(Stats(
            store => store.Record("GET", "/orders/1", [new JsonDiff("$.discount", DiffKind.MissingInShadow, "5", null)], TestJobs.Epoch),
            retainExamples: true));

        Assert.Contains("(absent)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(not retained)", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Wraps_tables_in_scrollable_containers_with_viewport_meta()
    {
        var html = DashboardRenderer.Render(Stats(store =>
            store.Record("GET", "/orders/1", [new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43")], TestJobs.Epoch)));
        var normalized = html.ReplaceLineEndings("\n");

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
