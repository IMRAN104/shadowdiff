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
    public void Stats_serialize_with_counters_queue_and_endpoint_diffs()
    {
        var stats = Stats(store =>
            store.Record("GET", "/orders/1", [new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", "43")], TestJobs.Epoch));
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(stats, WebJson));
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("counters").GetProperty("shadowJobsEnqueued").GetInt64());
        Assert.Equal(10, root.GetProperty("queue").GetProperty("capacity").GetInt32());
        var endpoint = root.GetProperty("endpoints")[0];
        Assert.Equal("GET /orders/{id}", endpoint.GetProperty("endpoint").GetString());
        Assert.Equal("ValueMismatch", endpoint.GetProperty("diffs")[0].GetProperty("kind").GetString());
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
