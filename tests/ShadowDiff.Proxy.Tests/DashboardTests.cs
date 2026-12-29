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
        var stats = Stats(store => store.Record("GET", "/health", [], TestJobs.Epoch));
        var html = DashboardRenderer.Render(stats with { Counters = ZeroCounters with { Completed = 1 } });

        Assert.Contains("GET /health", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"method\" lang=\"en\" dir=\"ltr\">GET</span> <span class=\"endpoint-path\" lang=\"en\" dir=\"ltr\">/health</span>", html, StringComparison.Ordinal);
        Assert.Contains("No drift.", html, StringComparison.Ordinal);
        Assert.Contains("banner banner-success", html, StringComparison.Ordinal);
        Assert.Contains("All recorded comparisons matched under the configured rules.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Recorded_comparisons_without_counted_comparisons_never_claim_success()
    {
        // The worker records a result before counting it, so this snapshot is reachable briefly.
        var clean = new EndpointSnapshot("GET /health", 1, 0, 0, []);
        var html = DashboardRenderer.Render(Direct(endpoints: [clean]));

        Assert.Contains("<dd class=\"stat-value numeric\">0</dd>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("banner banner-success", html, StringComparison.Ordinal);
        Assert.DoesNotContain("No drift detected", html, StringComparison.Ordinal);

        // Fewer counted comparisons than recorded ones is the same race with more traffic.
        html = DashboardRenderer.Render(Direct(counters: ZeroCounters with { Completed = 1 }, endpoints: [clean with { Compared = 2 }]));
        Assert.DoesNotContain("banner banner-success", html, StringComparison.Ordinal);

        html = DashboardRenderer.Render(Direct(counters: ZeroCounters with { Completed = 2 }, endpoints: [clean with { Compared = 2 }]));
        Assert.Contains("banner banner-success", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Endpoints_beyond_the_render_cap_are_omitted_with_a_notice()
    {
        var endpoints = Enumerable.Range(0, 150).Select(i => new EndpointSnapshot($"GET /e{i}", 1, 0, 0, [])).ToList();
        var html = DashboardRenderer.Render(Direct(counters: ZeroCounters with { Completed = 150 }, endpoints: endpoints));

        Assert.Equal(DashboardRenderer.MaxRenderedEndpoints, CountOccurrences(html, "<article class=\"card endpoint\""));
        Assert.Contains("data-endpoint-key=\"GET /e99\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-endpoint-key=\"GET /e100\"", html, StringComparison.Ordinal);
        Assert.Contains("<p data-i18n=\"limit.endpoints\" data-count=\"100\" data-total=\"150\">Showing 100 of 150 endpoints.</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-i18n=\"limit.rows\"", html, StringComparison.Ordinal);
        Assert.Contains("Full data for every endpoint is available in View JSON:</span> <a href=\"/shadowdiff/stats\" data-focus-key=\"limit-json\">", html, StringComparison.Ordinal);

        // Global figures and the heading badge still describe the whole snapshot.
        Assert.Contains("<span class=\"badge badge-neutral numeric\">150</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"stat-denominator\">/ 150</span>", html, StringComparison.Ordinal);

        // The notice sits above the list, inside the refreshed region.
        Assert.True(html.IndexOf("data-render-limit", StringComparison.Ordinal) < html.IndexOf("<div class=\"endpoint-list\">", StringComparison.Ordinal));
        Assert.True(html.IndexOf("data-refresh=\"content\"", StringComparison.Ordinal) < html.IndexOf("data-render-limit", StringComparison.Ordinal));
    }

    [Fact]
    public void Row_budget_running_out_inside_an_endpoint_stops_the_list()
    {
        var b = DiffRows(599, "$.b").Append(new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, "MaxDiffs", null)).ToList();
        var endpoints = new[]
        {
            new EndpointSnapshot("GET /a", 1, 1, 600, DiffRows(600, "$.a")),
            new EndpointSnapshot("GET /b", 1, 1, 599, b),
            new EndpointSnapshot("GET /c", 1, 0, 0, []),
        };
        var html = DashboardRenderer.Render(Direct(counters: ZeroCounters with { Completed = 3 }, endpoints: endpoints));

        Assert.Equal(DashboardRenderer.MaxRenderedDiffRows, CountOccurrences(html, " data-row-key=\""));
        Assert.Contains("data-row-key=\"$.b[399] | ValueMismatch\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-row-key=\"$.b[400] | ValueMismatch\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"row-truncated\"", html, StringComparison.Ordinal);
        Assert.Contains("data-i18n=\"endpoint.rowsOmitted.other\" data-count=\"200\">200 more difference rows for this endpoint are not shown.</p>", html, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(html, "data-i18n=\"endpoint.rowsOmitted"));

        // The truncated card still says the comparison stopped early, and no later card renders.
        Assert.Contains("Comparison stopped early", BodyBetween(html, "data-endpoint-key=\"GET /b\"", "</article>"), StringComparison.Ordinal);
        Assert.DoesNotContain("data-endpoint-key=\"GET /c\"", html, StringComparison.Ordinal);
        Assert.Contains(">Showing 2 of 3 endpoints.</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p data-i18n=\"limit.rows\" data-count=\"1,000\" data-total=\"1,200\">Showing 1,000 of 1,200 difference rows.</p>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_omitted_row_uses_singular_note()
    {
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1001, DiffRows(1001, "$.a"))]));

        Assert.Contains("data-count=\"1\">1 more difference row for this endpoint is not shown.</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-i18n=\"limit.endpoints\"", html, StringComparison.Ordinal);
        Assert.Contains(">Showing 1,000 of 1,001 difference rows.</p>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshot_exactly_at_the_render_caps_has_no_notice()
    {
        var rows = DiffRows(10, "$.x");
        var endpoints = Enumerable.Range(0, DashboardRenderer.MaxRenderedEndpoints).Select(i => new EndpointSnapshot($"GET /e{i}", 1, 1, 10, rows)).ToList();
        var html = DashboardRenderer.Render(Direct(endpoints: endpoints));

        Assert.Equal(DashboardRenderer.MaxRenderedEndpoints, CountOccurrences(html, "<article class=\"card endpoint\""));
        Assert.Equal(DashboardRenderer.MaxRenderedDiffRows, CountOccurrences(html, " data-row-key=\""));
        Assert.DoesNotContain("data-render-limit", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-i18n=\"endpoint.rowsOmitted", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Huge_snapshot_renders_bounded_output()
    {
        // The default store allows 1,000 endpoints with 1,000 difference keys each; long paths make each row large.
        var rows = Enumerable.Range(0, 1000)
            .Select(i => new DiffAggregateSnapshot("$." + new string('p', 400) + i.ToString(System.Globalization.CultureInfo.InvariantCulture), DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null))
            .ToList();
        var endpoints = Enumerable.Range(0, 1000).Select(i => new EndpointSnapshot($"GET /e{i}", 1, 1, 1000, rows)).ToList();

        var html = DashboardRenderer.Render(Direct(endpoints: endpoints));

        Assert.True(html.Length < 4_000_000, $"Rendered {html.Length} characters");
        Assert.Equal(DashboardRenderer.MaxRenderedDiffRows, CountOccurrences(html, " data-row-key=\""));
        Assert.Contains(">Showing 1 of 1,000 endpoints.</p>", html, StringComparison.Ordinal);
        Assert.Contains(">Showing 1,000 of 1,000,000 difference rows.</p>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge badge-neutral numeric\">1,000</span>", html, StringComparison.Ordinal);
    }

    private static List<DiffAggregateSnapshot> DiffRows(int count, string prefix) =>
        Enumerable.Range(0, count)
            .Select(i => new DiffAggregateSnapshot($"{prefix}[{i}]", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null))
            .ToList();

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

        Assert.Contains("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">", html, StringComparison.Ordinal);
        Assert.Contains(".table-wrap {", html, StringComparison.Ordinal);
        Assert.Contains("overflow-x: auto;", html, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(html, "<div class=\"table-wrap\">\n<table class=\"diff-table\""));
        Assert.Equal(1, CountOccurrences(html, "<table"));
        Assert.Equal(7, CountOccurrences(html, "<th scope=\"col\""));
        Assert.Contains("<caption data-i18n=\"table.captionOn\">Latest examples · All times UTC</caption>", html, StringComparison.Ordinal);
        Assert.Contains("Legacy (primary)", html, StringComparison.Ordinal);
        Assert.Contains("Rewrite (shadow)", html, StringComparison.Ordinal);

        // Pipeline counters are description lists, not a table.
        Assert.Equal(3, CountOccurrences(html, "<dl class=\"metric-list\">"));

        // Compact layouts get visible cell labels that are hidden from assistive technology (headers stay in thead).
        Assert.Contains("<span class=\"cell-label\" aria-hidden=\"true\" data-i18n=\"col.legacy\">Legacy (primary)</span>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DiffKind.ValueMismatch, "Value differs", "badge-warning")]
    [InlineData(DiffKind.TypeMismatch, "Different types", "badge-info")]
    [InlineData(DiffKind.MissingInShadow, "Missing in rewrite", "badge-danger")]
    [InlineData(DiffKind.ExtraInShadow, "Only in rewrite", "badge-accent")]
    [InlineData(DiffKind.ArrayLengthMismatch, "Array length differs", "badge-info")]
    [InlineData(DiffKind.NullMismatch, "Null on one side", "badge-warning")]
    [InlineData(DiffKind.ComparisonTruncated, "Comparison incomplete", "badge-warning")]
    public void Every_kind_has_plain_label_and_exact_enum(DiffKind kind, string label, string badge)
    {
        var diff = new DiffAggregateSnapshot("$.x", kind, 2, TestJobs.Epoch, TestJobs.Epoch, "1", "2");
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /x", 2, 2, 2, [diff])], examplesRetained: true));

        Assert.Contains($">{label}<", html, StringComparison.Ordinal);
        Assert.Contains($"<code class=\"kind-enum\" lang=\"en\" dir=\"ltr\">{kind}</code>", html, StringComparison.Ordinal);
        Assert.Contains($"class=\"badge {badge}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_kind_uses_neutral_other_label()
    {
        var diff = new DiffAggregateSnapshot("$.x", (DiffKind)99, 1, TestJobs.Epoch, TestJobs.Epoch, null, null);
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /x", 1, 1, 1, [diff])]));

        Assert.Contains("<span class=\"badge badge-neutral\" data-i18n=\"kind.other\">Other difference</span>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"kind-enum\" lang=\"en\" dir=\"ltr\">99</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Truncation_is_not_clean_and_budget_stays_visible_with_examples_off()
    {
        var stats = Stats(
            store => store.Record("GET", "/big", [new JsonDiff("$", DiffKind.ComparisonTruncated, "MaxTraversalSteps", null)], TestJobs.Epoch),
            retainExamples: false);
        var html = DashboardRenderer.Render(stats with { Counters = ZeroCounters with { Truncated = 1 } });

        Assert.DoesNotContain("No drift", html, StringComparison.Ordinal);
        Assert.DoesNotContain("banner banner-success", html, StringComparison.Ordinal);
        Assert.Contains("Comparison incomplete", html, StringComparison.Ordinal);
        Assert.Contains("Comparison stopped early", html, StringComparison.Ordinal);
        Assert.Contains("Some comparisons are incomplete", html, StringComparison.Ordinal);
        Assert.Contains("1 comparison reached a configured limit. More differences may exist.", html, StringComparison.Ordinal);
        Assert.Contains("<code lang=\"en\" dir=\"ltr\">MaxTraversalSteps</code>", html, StringComparison.Ordinal);
        Assert.Contains("Maximum comparison work reached.", html, StringComparison.Ordinal);
        Assert.Contains("class=\"row-truncated\"", html, StringComparison.Ordinal);

        // The budget name is diagnostic, never presented as a legacy response value.
        Assert.DoesNotContain("<code class=\"example\" lang=\"en\" dir=\"ltr\">MaxTraversalSteps</code>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cell-legacy", BodyBetween(html, "class=\"row-truncated\"", "</tr>"), StringComparison.Ordinal);
    }

    [Fact]
    public void Truncation_with_unknown_reason_uses_generic_explanation()
    {
        var marker = new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, null, null);
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /big", 1, 0, 0, [marker])]));

        Assert.Contains("Comparison limit reached.", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Drift_with_truncation_shows_both_statuses()
    {
        var diffs = new[]
        {
            new DiffAggregateSnapshot("$.a", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null),
            new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, "MaxDiffs", null),
        };
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1, diffs)]));

        Assert.Contains("Drift detected", html, StringComparison.Ordinal);
        Assert.Contains(">Incomplete<", html, StringComparison.Ordinal);
        Assert.Contains("Maximum number of differences reached.", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Storage_rejections_render_warning_banner()
    {
        var html = DashboardRenderer.Render(Direct(rejected: 1234, endpoints: [new EndpointSnapshot("GET /a", 1, 0, 0, [])]));

        Assert.Contains("Some details could not be stored", html, StringComparison.Ordinal);
        Assert.Contains("1,234 records were rejected because storage limits were reached. Endpoint details may be incomplete.", html, StringComparison.Ordinal);
        Assert.Contains("data-count=\"1,234\"", html, StringComparison.Ordinal);
        Assert.Contains("Rejected by storage limits", html, StringComparison.Ordinal);
        Assert.DoesNotContain("banner banner-success", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Drift_without_detail_rows_stays_drift()
    {
        var html = DashboardRenderer.Render(Direct(rejected: 1, endpoints: [new EndpointSnapshot("GET /a", 3, 2, 5, [])]));

        Assert.Contains("Drift detected", html, StringComparison.Ordinal);
        Assert.Contains("Differences were detected, but their details are unavailable.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("No drift", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Endpoint_without_comparisons_is_not_clean()
    {
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 0, 0, 0, [])]));

        Assert.Contains("No comparisons yet.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("No drift", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 100, "value=\"0\"", "0%", null)]
    [InlineData(12, 100, "value=\"12\"", "12%", null)]
    [InlineData(80, 100, "value=\"80\"", "80%", "Queue nearly full")]
    [InlineData(99, 100, "value=\"99\"", "99%", "Queue nearly full")]
    [InlineData(100, 100, "value=\"100\"", "100%", "Queue full")]
    [InlineData(150, 100, "value=\"100\"", "100%", "Queue full")]
    public void Queue_meter_reflects_occupancy(int depth, int capacity, string meterValue, string percent, string? note)
    {
        var html = DashboardRenderer.Render(Direct(queue: new QueueStats(depth, capacity)));

        Assert.Contains("<meter class=\"queue-meter\"", html, StringComparison.Ordinal);
        Assert.Contains(meterValue, html, StringComparison.Ordinal);
        Assert.Contains($"<span class=\"numeric\">{percent}</span>", html, StringComparison.Ordinal);
        Assert.Contains($"{depth} / {capacity}", html, StringComparison.Ordinal);
        if (note is null)
        {
            Assert.DoesNotContain("Queue nearly full", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Queue full", html, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($">{note}<", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Queue_without_capacity_does_not_divide()
    {
        var html = DashboardRenderer.Render(Direct(queue: new QueueStats(3, 0)));

        Assert.Contains("Queue capacity unavailable", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<meter", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Large_counters_are_formatted_with_separators_without_precision_loss()
    {
        var counters = new ShadowCounters(long.MaxValue, 1_000_000, 0, 0, 0, long.MaxValue, long.MaxValue, 12_480, 1_234_567);
        var html = DashboardRenderer.Render(Direct(counters: counters));

        Assert.Contains("9,223,372,036,854,775,807", html, StringComparison.Ordinal);
        Assert.Contains(">18,446,744,073,709,551,614<", html, StringComparison.Ordinal);
        Assert.Contains("1,000,000", html, StringComparison.Ordinal);
        Assert.Contains("12,480", html, StringComparison.Ordinal);
        Assert.Contains("1,234,567", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Http_status_mismatch_gets_status_label_only_with_matching_examples()
    {
        var status = new DiffAggregateSnapshot("$", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, "HTTP 200", "HTTP 500");
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1, [status])], examplesRetained: true));
        Assert.Contains("HTTP status differs", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"example\" lang=\"en\" dir=\"ltr\">HTTP 500</code>", html, StringComparison.Ordinal);

        var withheld = status with { ExamplePrimary = null, ExampleShadow = null };
        html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1, [withheld])]));
        Assert.DoesNotContain("HTTP status differs", html, StringComparison.Ordinal);
        Assert.Contains("Value differs", html, StringComparison.Ordinal);

        var lookalike = status with { ExampleShadow = "HTTP 5000" };
        html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1, [lookalike])], examplesRetained: true));
        Assert.DoesNotContain("HTTP status differs", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_examples_use_disclosure_with_stable_key()
    {
        var longValue = "\"" + new string('a', 200) + "<i>\"";
        var diff = new DiffAggregateSnapshot("$.blob", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, longValue, "\"short\"");
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1, [diff])], examplesRetained: true));

        Assert.Equal(1, CountOccurrences(html, "<details class=\"example-long\""));
        Assert.Contains("data-key=\"GET /a | $.blob | ValueMismatch | primary\"", html, StringComparison.Ordinal);
        Assert.Contains("Show full value", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"example example-preview\" lang=\"en\" dir=\"ltr\">&quot;" + new string('a', 119) + "&hellip;</code>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;i&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<i>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"example\" lang=\"en\" dir=\"ltr\">&quot;short&quot;</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_brand_header_and_footer()
    {
        var html = DashboardRenderer.Render(Direct());

        Assert.Contains("<title data-i18n=\"doc.title\">Response comparisons · ShadowDiff</title>", html, StringComparison.Ordinal);
        Assert.Contains("<a class=\"skip-link\" href=\"#main\"", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"brand-name\">Imran Emon</span>", html, StringComparison.Ordinal);
        Assert.Contains("<a class=\"product-name\" href=\"/shadowdiff\">ShadowDiff</a>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://demos.imranemon.xyz/\"", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/shadowdiff\" aria-current=\"page\"", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/shadowdiff/stats\"", html, StringComparison.Ordinal);
        Assert.Contains("<select class=\"language-select\" id=\"language\"", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"bn\" lang=\"bn\">বাংলা</option>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"theme-toggle\" aria-label=\"Dark mode\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"false\"", html, StringComparison.Ordinal);
        Assert.Contains("ie.theme", html, StringComparison.Ordinal);
        Assert.Contains("ie.lang", html, StringComparison.Ordinal);
        Assert.Contains("Senior .NET Engineer", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/IMRAN104\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://github.com/IMRAN104/shadowdiff\"", html, StringComparison.Ordinal);
        Assert.Contains("&copy; 2024 Imran Emon", html, StringComparison.Ordinal);
        Assert.Contains("Statistics are held in memory and reset when the proxy restarts.", html, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"icon\" type=\"image/svg+xml\" href=\"data:image/svg+xml,", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(html, "<meta name=\"theme-color\""));
        Assert.DoesNotContain("http://", html.Replace("http://www.w3.org/2000/svg", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Theme_bootstrap_runs_before_styles()
    {
        var html = DashboardRenderer.Render(Direct());

        Assert.True(html.IndexOf("<script>", StringComparison.Ordinal) < html.IndexOf("<style>", StringComparison.Ordinal));
        Assert.Contains("localStorage.getItem(\"ie.theme\")", DashboardScript.Bootstrap, StringComparison.Ordinal);
        Assert.Contains("localStorage.getItem(\"ie.lang\")", DashboardScript.Bootstrap, StringComparison.Ordinal);
        Assert.Contains("prefers-color-scheme: dark", DashboardScript.Bootstrap, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("title", "রেসপন্স তুলনা")]
    [InlineData("endpoint.drift", "ড্রিফট পাওয়া গেছে")]
    [InlineData("endpoint.noDrift", "কোনো ড্রিফট নেই।")]
    [InlineData("pipeline.title", "পাইপলাইনের অবস্থা")]
    [InlineData("theme.dark", "ডার্ক মোড")]
    [InlineData("language", "ভাষা")]
    [InlineData("empty.title", "এখনও কোনো তুলনা হয়নি।")]
    [InlineData("summary.stoppedEarly", "{n}টি আগেই থেমে গেছে")]
    public void Bengali_dictionary_translates_hooked_strings(string key, string bengali)
    {
        Assert.Contains($"\"{key}\": \"{bengali}\"", DashboardScript.Main, StringComparison.Ordinal);

        var html = DashboardRenderer.Render(Direct(
            counters: ZeroCounters with { Truncated = 1 },
            endpoints: [new EndpointSnapshot("GET /a", 1, 1, 1, [new DiffAggregateSnapshot("$", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null)]), new EndpointSnapshot("GET /b", 1, 0, 0, [])]));
        var empty = DashboardRenderer.Render(Direct());
        Assert.True(
            html.Contains($"data-i18n=\"{key}\"", StringComparison.Ordinal) || html.Contains($"data-i18n-aria=\"{key}\"", StringComparison.Ordinal)
            || empty.Contains($"data-i18n=\"{key}\"", StringComparison.Ordinal),
            $"No hook for {key}");
    }

    private static readonly string[] BudgetNames = ["MaxDiffs", "MaxOutputBytes", "MaxTraversalSteps", "Other"];

    [Fact]
    public void Every_hooked_key_has_a_bengali_translation()
    {
        var diffs = new[]
        {
            new DiffAggregateSnapshot("$.a", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null),
            new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, "MaxDiffs", null),
        };
        var everyKind = Enum.GetValues<DiffKind>()
            .Append((DiffKind)999)
            .Select(k => new DiffAggregateSnapshot("$." + k, k, 1, TestJobs.Epoch, TestJobs.Epoch, "HTTP 200", "HTTP 500"))
            .Concat(BudgetNames.Select(b =>
                new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, b, null)))
            .Append(new DiffAggregateSnapshot("$.long", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, new string('a', 200), null))
            .ToList();
        var pages = new[]
        {
            DashboardRenderer.Render(Direct()),
            DashboardRenderer.Render(Direct(counters: ZeroCounters with { Failed = 1 })),
            DashboardRenderer.Render(Direct(queue: new QueueStats(0, 0))),
            DashboardRenderer.Render(Direct(queue: new QueueStats(80, 100))),
            DashboardRenderer.Render(Direct(queue: new QueueStats(100, 100))),
            DashboardRenderer.Render(Direct(counters: ZeroCounters with { Truncated = 1 }, rejected: 1, endpoints: [new EndpointSnapshot("GET /a", 1, 1, 2, diffs)])),
            DashboardRenderer.Render(Direct(counters: ZeroCounters with { Truncated = 2 }, rejected: 2, endpoints: [new EndpointSnapshot("GET /a", 1, 1, 2, diffs)])),
            DashboardRenderer.Render(Direct(counters: ZeroCounters with { Completed = 1 }, endpoints: [new EndpointSnapshot("GET /b", 1, 0, 0, [])], examplesRetained: true)),
            DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /c", 0, 0, 0, []), new EndpointSnapshot("GET /d", 1, 1, 1, [])])),
            DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /e", 1, 1, 1, [diffs[1]])])),
            DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /f", 9, 9, 9, everyKind)], examplesRetained: true)),
            DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /f", 9, 9, 9, everyKind)])),
            DashboardRenderer.Render(Direct(endpoints: [.. Enumerable.Range(0, 101).Select(i => new EndpointSnapshot($"GET /g{i}", 1, 1, 12, DiffRows(12, "$.g")))])),
            DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /h", 1, 1, 1001, DiffRows(1001, "$.h"))])),
        };

        var keys = pages
            .SelectMany(p => Regex.Matches(p, "data-i18n(?:-aria)?=\"([^\"]+)\"").Select(m => m.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(keys);
        var bengali = DictionaryKeys("BN");
        Assert.All(keys, key => Assert.Contains(key, bengali));

        // Strings the script sets itself (refresh states and announcements) are translated too.
        var english = DictionaryKeys("EN");
        Assert.NotEmpty(english);
        Assert.All(english, key => Assert.Contains(key, bengali));
    }

    private static HashSet<string> DictionaryKeys(string name)
    {
        var main = DashboardScript.Main.ReplaceLineEndings("\n");
        var body = BodyBetween(main, $"var {name} = {{", "\n  };");
        return Regex.Matches(body, "^\\s*\"([^\"]+)\": \"", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void Uses_progressive_refresh_with_noscript_fallback_instead_of_meta_refresh()
    {
        var html = DashboardRenderer.Render(Direct());

        Assert.DoesNotContain("http-equiv=\"refresh\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("location.reload", html, StringComparison.Ordinal);
        Assert.Contains($"data-refresh-seconds=\"{DashboardRenderer.RefreshSeconds}\"", html, StringComparison.Ordinal);
        Assert.Equal(5, DashboardRenderer.RefreshSeconds);
        Assert.Contains("<noscript><p class=\"noscript-note\">Automatic updates are unavailable. <a href=\"/shadowdiff\">Refresh dashboard</a></p></noscript>", html, StringComparison.Ordinal);
        Assert.Contains("data-refresh=\"snapshot\"", html, StringComparison.Ordinal);
        Assert.Contains("data-refresh=\"content\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"refresh-toggle\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"refresh-status\" role=\"status\" aria-live=\"polite\"", html, StringComparison.Ordinal);

        // The header and footer sit outside every refreshed region.
        var content = html.IndexOf("data-refresh=\"content\"", StringComparison.Ordinal);
        Assert.True(html.IndexOf("</header>", StringComparison.Ordinal) < content);
        Assert.True(html.IndexOf("<footer", StringComparison.Ordinal) > content);
        Assert.Contains("cache: \"no-store\"", DashboardScript.Main, StringComparison.Ordinal);
        Assert.Contains("DOMParser", DashboardScript.Main, StringComparison.Ordinal);
    }

    [Fact]
    public void Withheld_examples_never_render_even_if_the_snapshot_carries_them()
    {
        // A store other than InMemoryDiffStore could hand over values despite ExamplesRetained=false.
        var leaky = new[]
        {
            new DiffAggregateSnapshot("$.email", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, "\"alice@example.com\"", "\"bob@example.com\""),
            new DiffAggregateSnapshot("$", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, "HTTP 200", "HTTP 500"),
            new DiffAggregateSnapshot("$.blob", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, new string('s', 300), "x"),
            new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, "MaxDiffs", "secret-marker"),
        };
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a", 1, 1, 3, leaky)]));

        Assert.DoesNotContain("alice@example.com", html, StringComparison.Ordinal);
        Assert.DoesNotContain("bob@example.com", html, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTP 500", html, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTP status differs", html, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('s', 120), html, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"example-long\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-marker", html, StringComparison.Ordinal);
        Assert.Equal(6, CountOccurrences(html, "<code class=\"example example-missing\" lang=\"en\" dir=\"ltr\">(not retained)</code>"));
        // The allowlisted truncation budget is diagnostic, not a response value, and stays visible.
        Assert.Contains("<code lang=\"en\" dir=\"ltr\">MaxDiffs</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_and_endpoints_carry_stable_encoded_keys_for_refresh_reconciliation()
    {
        var diffs = new[]
        {
            new DiffAggregateSnapshot("$.a<b>", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null),
            new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, "MaxDiffs", null),
        };
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /x\"y", 1, 1, 1, diffs)]));

        Assert.Contains("data-endpoint-key=\"GET /x&quot;y\"", html, StringComparison.Ordinal);
        Assert.Contains("<tr role=\"row\" data-row-key=\"$.a&lt;b&gt; | ValueMismatch\">", html, StringComparison.Ordinal);
        Assert.Contains("<tr role=\"row\" class=\"row-truncated\" data-row-key=\"$ | ComparisonTruncated\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Live_region_and_focus_outlines_stay_available_in_compact_layouts()
    {
        var css = DashboardStyles.Css.ReplaceLineEndings("\n");

        // An empty status region is collapsed visually but not removed from the accessibility tree.
        var empty = BodyBetween(css, ".refresh-status:empty {", "}");
        Assert.DoesNotContain("display: none", empty, StringComparison.Ordinal);
        Assert.Contains("clip-path: inset(50%)", empty, StringComparison.Ordinal);

        // The clipping table wrapper reserves the 3px outline + 3px offset around edge-aligned controls.
        var wrap = BodyBetween(css, ".table-wrap {", "}");
        Assert.Contains("overflow-x: auto", wrap, StringComparison.Ordinal);
        Assert.Contains("padding: 6px", wrap, StringComparison.Ordinal);
        Assert.Contains("margin: -6px", wrap, StringComparison.Ordinal);
        Assert.Contains(":focus-visible {\n  outline: 3px solid var(--focus);\n  outline-offset: 3px;", css, StringComparison.Ordinal);
    }

    [Fact]
    public void Saved_bengali_preference_hides_content_until_translated()
    {
        Assert.Contains("root.classList.add(\"i18n-pending\")", DashboardScript.Bootstrap, StringComparison.Ordinal);
        Assert.Contains("root.classList.remove(\"i18n-pending\")", DashboardScript.Main, StringComparison.Ordinal);
        Assert.Contains("html.i18n-pending body", DashboardStyles.Css, StringComparison.Ordinal);
    }

    [Fact]
    public void Technical_identifiers_stay_english_and_left_to_right()
    {
        var html = DashboardRenderer.Render(Stats(s =>
            s.Record("GET", "/orders/1", [new JsonDiff("$.total", DiffKind.ValueMismatch, "42.75", null)], TestJobs.Epoch)));

        Assert.Contains("<span class=\"method\" lang=\"en\" dir=\"ltr\">GET</span>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"path\" lang=\"en\" dir=\"ltr\">$.total</code>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"kind-enum\" lang=\"en\" dir=\"ltr\">ValueMismatch</code>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"example\" lang=\"en\" dir=\"ltr\">42.75</code>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"example example-missing\" lang=\"en\" dir=\"ltr\">(absent)</code>", html, StringComparison.Ordinal);
        Assert.Contains("<time class=\"numeric\" lang=\"en\" dir=\"ltr\" datetime=", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<code class=\"path\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<time class=\"numeric\" datetime=", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Bengali_utc_label_says_times_are_in_utc()
    {
        Assert.DoesNotContain("সব সময়", DashboardScript.Main, StringComparison.Ordinal);
        Assert.Contains("\"table.captionOn\": \"সর্বশেষ উদাহরণ · সময় UTC অনুযায়ী\"", DashboardScript.Main, StringComparison.Ordinal);
        Assert.Contains("সময় UTC অনুযায়ী।\"", DashboardScript.Main, StringComparison.Ordinal);
    }

    [Fact]
    public void Disabled_buttons_and_disclosures_have_visible_states()
    {
        Assert.Contains(".btn:disabled {", DashboardStyles.Css, StringComparison.Ordinal);
        Assert.Contains("cursor: not-allowed;", DashboardStyles.Css, StringComparison.Ordinal);
        Assert.Contains(".pipeline-help summary::before {", DashboardStyles.Css, StringComparison.Ordinal);
        Assert.Contains(".pipeline-help[open] summary::before {", DashboardStyles.Css, StringComparison.Ordinal);
        Assert.Contains(".diff-table tbody tr:hover .example {", DashboardStyles.Css, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_distinct_identifiers_render_distinctly()
    {
        var css = DashboardStyles.Css.ReplaceLineEndings("\n");
        Assert.Contains("white-space: break-spaces", BodyBetween(css, ".endpoint-path {", "}"), StringComparison.Ordinal);
        Assert.Contains("white-space: break-spaces", BodyBetween(css, "\n.path {", "}"), StringComparison.Ordinal);
        Assert.Contains("white-space: pre-wrap", BodyBetween(css, "\n.example {", "}"), StringComparison.Ordinal);

        var diffs = new[]
        {
            new DiffAggregateSnapshot("$.a b", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, "\"x  y\"", "\"x y\""),
            new DiffAggregateSnapshot("$.a  b", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, null, null),
        };
        var html = DashboardRenderer.Render(Direct(endpoints: [new EndpointSnapshot("GET /a  b", 1, 1, 2, diffs)], examplesRetained: true));

        Assert.Contains("<code class=\"path\" lang=\"en\" dir=\"ltr\">$.a b</code>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"path\" lang=\"en\" dir=\"ltr\">$.a  b</code>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"endpoint-path\" lang=\"en\" dir=\"ltr\">/a  b</span>", html, StringComparison.Ordinal);
        Assert.Contains("&quot;x  y&quot;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Bengali_labels_meet_minimum_size_and_line_height()
    {
        var css = DashboardStyles.Css.ReplaceLineEndings("\n");
        var start = css.IndexOf("html[lang=\"bn\"] .badge,", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var selectors = css[start..css.IndexOf('{', start)];
        foreach (var selector in new[] { ".badge", ".stat-sub", ".diff-table caption", ".diff-table th", ".cell-label", ".show-full" })
        {
            Assert.Contains("html[lang=\"bn\"] " + selector, selectors, StringComparison.Ordinal);
        }

        var body = BodyBetween(css, selectors + "{", "}");
        Assert.Contains("font-size: var(--text-sm);", body, StringComparison.Ordinal);
        Assert.Contains("--text-sm: 0.875rem;", css, StringComparison.Ordinal);
        Assert.Contains("line-height: 1.7;", body, StringComparison.Ordinal);

        // English sizes are unchanged.
        Assert.Contains("font-size: var(--text-xs)", BodyBetween(css, "\n.badge {", "}"), StringComparison.Ordinal);
        Assert.Contains("line-height: 1.5", BodyBetween(css, "\n.badge {", "}"), StringComparison.Ordinal);
    }

    public static TheoryData<string> ScriptScenarios() => new()
    {
        "first_refresh_waits_one_interval_and_uses_same_origin_no_store",
        "successful_refresh_updates_regions_but_keeps_shell",
        "only_one_request_in_flight_and_timeout_aborts_it",
        "pause_cancels_request_before_headers",
        "pause_discards_response_whose_body_arrives_later",
        "authentication_failure_stops_polling_and_locks_controls",
        "forbidden_is_treated_as_authentication_failure",
        "failures_back_off_and_keep_last_snapshot",
        "retry_recovery_moves_focus_to_pause_control",
        "retry_works_while_paused",
        "refresh_preserves_endpoint_and_row_order",
        "focused_summary_does_not_block_refresh_and_keeps_focus",
        "focused_disclosure_that_disappears_defers_until_focus_moves",
        "focused_disclosure_leaving_by_blur_also_releases_update",
        "text_selection_defers_update_and_shows_waiting_state",
        "clearing_selection_applies_held_update_without_new_request",
        "paused_manual_retry_shows_waiting_and_completes_when_selection_clears",
        "paused_polling_drops_automatic_held_update",
        "failure_clears_stale_waiting_label",
        "retry_during_automatic_request_starts_fresh_request",
        "open_disclosures_survive_refresh",
        "disclosure_opened_before_its_toggle_event_stays_open",
        "scroll_anchor_keeps_row_midway_through_endpoint",
        "scroll_anchor_compensates_for_inserted_content",
        "inline_script_in_refreshed_region_is_not_imported",
        "hidden_document_skips_polling",
        "invalid_snapshot_is_an_error",
        "saved_bengali_hides_page_until_translated",
        "bootstrap_failsafe_reveals_page_without_body_script",
        "bengali_guard_timer_starts_after_parsing",
        "bengali_limit_notice_fills_shown_and_total_counts",
        "english_default_never_hides_page",
        "language_switch_persists_and_restores_english",
        "storage_clear_resets_language_and_theme",
        "theme_toggle_persists_choice",
    };

    /// <summary>
    /// Runs the real <see cref="DashboardScript"/> text in Node against server-rendered pages, with a
    /// minimal DOM, fake timers and a scripted fetch (tests/ShadowDiff.Proxy.Tests/DashboardScriptHarness.js).
    /// Skipped locally when <c>node</c> is not on PATH; fails under CI (see <see cref="NodeTheoryAttribute"/>).
    /// </summary>
    [NodeTheory]
    [MemberData(nameof(ScriptScenarios))]
    public void Dashboard_script_scenario(string scenario)
    {
        var updatedDiffs = new[]
        {
            new DiffAggregateSnapshot("$.new", DiffKind.ExtraInShadow, 1, TestJobs.Epoch, TestJobs.Epoch, null, "1"),
            new DiffAggregateSnapshot("$.y", DiffKind.TypeMismatch, 4, TestJobs.Epoch, TestJobs.Epoch, "1", "\"1\""),
            new DiffAggregateSnapshot("$.x", DiffKind.ValueMismatch, 5, TestJobs.Epoch, TestJobs.Epoch, new string('a', 200), "\"b\""),
            new DiffAggregateSnapshot("$", DiffKind.ComparisonTruncated, 1, TestJobs.Epoch, TestJobs.Epoch, "MaxDiffs", null),
        };
        var initial = Direct(
            counters: ZeroCounters with { Completed = 4, TotalDiffs = 3 },
            endpoints:
            [
                new EndpointSnapshot("GET /a", 3, 2, 2, [updatedDiffs[2] with { Count = 1 }, updatedDiffs[1] with { Count = 1 }]),
                new EndpointSnapshot("GET /b", 1, 1, 1, [new DiffAggregateSnapshot("$.z", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, "1", "2")]),
            ],
            examplesRetained: true);
        var updated = initial with
        {
            GeneratedAt = TestJobs.Epoch.AddSeconds(5),
            Counters = ZeroCounters with { Completed = 10, Truncated = 1, TotalDiffs = 12 },
            Endpoints =
            [
                new EndpointSnapshot("GET /c", 1, 1, 1, [new DiffAggregateSnapshot("$.c", DiffKind.ValueMismatch, 1, TestJobs.Epoch, TestJobs.Epoch, "1", "2")]),
                initial.Endpoints[1],
                new EndpointSnapshot("GET /a", 9, 8, 10, updatedDiffs),
            ],
        };

        // The same refresh, except the long legacy example for GET /a $.x became short (no disclosure).
        var shortened = updated with
        {
            Endpoints = [updated.Endpoints[0], updated.Endpoints[1], updated.Endpoints[2] with { Diffs = [updatedDiffs[0], updatedDiffs[1], updatedDiffs[2] with { ExamplePrimary = "\"a\"" }, updatedDiffs[3]] }],
        };
        var updatedHtml = DashboardRenderer.Render(updated);
        const string ContentStart = "data-refresh=\"content\">\n";
        Assert.Contains(ContentStart, updatedHtml, StringComparison.Ordinal);
        var capped = initial with
        {
            Endpoints = [.. Enumerable.Range(0, DashboardRenderer.MaxRenderedEndpoints + 20).Select(i => new EndpointSnapshot($"GET /e{i}", 1, 0, 0, []))],
        };

        var input = Path.Combine(Path.GetTempPath(), $"shadowdiff-dashboard-{Guid.NewGuid():N}.json");
        File.WriteAllText(input, JsonSerializer.Serialize(new
        {
            bootstrap = DashboardScript.Bootstrap,
            main = DashboardScript.Main,
            pages = new Dictionary<string, string>
            {
                ["initial"] = DashboardRenderer.Render(initial),
                ["updated"] = updatedHtml,
                ["shortened"] = DashboardRenderer.Render(shortened),
                // A response carrying markup the dashboard never renders: an inline script inside a refreshed region.
                ["scripted"] = updatedHtml.Replace(ContentStart, ContentStart + "<script>window.injected = true;</script>\n", StringComparison.Ordinal),
                ["capped"] = DashboardRenderer.Render(capped),
            },
        }));
        try
        {
            var (exitCode, output) = NodeTheoryAttribute.Run(HarnessPath(), input, scenario);
            Assert.True(exitCode == 0, output);
            Assert.Contains("PASS " + scenario, output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(input);
        }
    }

    [NodeFact]
    public void Script_scenarios_match_the_harness()
    {
        var (exitCode, output) = NodeTheoryAttribute.Run(HarnessPath(), "--list");
        Assert.Equal(0, exitCode);
        var listed = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal);
        Assert.Equal(ScriptScenarios().Cast<object[]>().Select(row => (string)row[0]).Order(StringComparer.Ordinal), listed);
    }

    [Fact]
    public void Node_probe_skips_locally_only_when_node_is_missing()
    {
        var missing = NodeTheoryAttribute.Classify(() => throw new System.ComponentModel.Win32Exception(2, "No such file or directory"));
        Assert.Equal(NodeProbeOutcome.NotFound, missing.Outcome);
        Assert.NotNull(NodeTheoryAttribute.SkipFor(missing, ci: false));
        Assert.Null(NodeTheoryAttribute.SkipFor(missing, ci: true));

        var available = NodeTheoryAttribute.Classify(() => (0, "v24.0.0\n"));
        Assert.Equal(NodeProbeOutcome.Available, available.Outcome);
        Assert.Null(NodeTheoryAttribute.SkipFor(available, ci: false));

        // A node that exists but misbehaves is never mistaken for a missing one; the diagnostics say why.
        var denied = NodeTheoryAttribute.Classify(() => throw new System.ComponentModel.Win32Exception(13, "Permission denied"));
        var timedOut = NodeTheoryAttribute.Classify(() => (-1, "\nnode timed out"));
        var crashed = NodeTheoryAttribute.Classify(() => (127, "error while loading shared libraries"));
        foreach (var (probe, detail) in new[] { (denied, "Permission denied"), (timedOut, "node timed out"), (crashed, "exited with 127: error while loading shared libraries") })
        {
            Assert.Equal(NodeProbeOutcome.Failed, probe.Outcome);
            Assert.Contains(detail, probe.Diagnostic, StringComparison.Ordinal);
            Assert.Null(NodeTheoryAttribute.SkipFor(probe, ci: false));
        }
    }

    private static string HarnessPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "ShadowDiff.Proxy.Tests", "DashboardScriptHarness.js");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("DashboardScriptHarness.js not found above " + AppContext.BaseDirectory);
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

    private static string BodyBetween(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Missing {start}");
        var to = text.IndexOf(end, from, StringComparison.Ordinal);
        return text[from..to];
    }

    private static List<string> ScriptBodies(string html) =>
        Regex.Matches(html.ReplaceLineEndings("\n"), "<script>\n(.*?)\n</script>", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value)
            .ToList();

    private static ShadowDiffStats Direct(
        ShadowCounters? counters = null,
        QueueStats? queue = null,
        long rejected = 0,
        IReadOnlyList<EndpointSnapshot>? endpoints = null,
        bool examplesRetained = false) =>
        new(TestJobs.Epoch, counters ?? ZeroCounters, queue ?? new QueueStats(0, 100), rejected, endpoints ?? [], examplesRetained);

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

/// <summary>
/// Theory that needs a <c>node</c> executable. Locally it is skipped only when node is genuinely not
/// installed (the executable cannot be found); under CI (the <c>CI</c> environment variable is set, as on
/// GitHub Actions) it runs and fails instead, so a missing node can never turn the refresh-logic coverage
/// into silent skips. A node that is present but broken (timeout, nonzero exit, access denied) always
/// fails the tests with the probe's diagnostics.
/// </summary>
public sealed class NodeTheoryAttribute : TheoryAttribute
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(60);

    private static readonly Lazy<NodeProbe> Probe = new(() => Classify(() => RunToEnd(Start("--version"))));

    public NodeTheoryAttribute()
    {
        Skip = SkipReason;
    }

    internal static string? SkipReason => SkipFor(Probe.Value, !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")));

    internal static string? SkipFor(NodeProbe probe, bool ci) =>
        probe.Outcome == NodeProbeOutcome.NotFound && !ci ? "node is not on PATH (required when CI is set)" : null;

    /// <summary>Runs <c>node --version</c> through <paramref name="probe"/> and classifies the result.</summary>
    internal static NodeProbe Classify(Func<(int ExitCode, string Output)> probe)
    {
        try
        {
            var (exitCode, output) = probe();
            return exitCode == 0
                ? new NodeProbe(NodeProbeOutcome.Available, output.Trim())
                : new NodeProbe(NodeProbeOutcome.Failed, $"`node --version` exited with {exitCode}: {output.Trim()}");
        }
        catch (System.ComponentModel.Win32Exception e) when (IsNotFound(e))
        {
            return new NodeProbe(NodeProbeOutcome.NotFound, e.Message);
        }
        catch (Exception e)
        {
            return new NodeProbe(NodeProbeOutcome.Failed, $"`node --version` could not run: {e}");
        }
    }

    // ENOENT on Unix and ERROR_FILE_NOT_FOUND on Windows are both 2; ERROR_PATH_NOT_FOUND is 3.
    private static bool IsNotFound(System.ComponentModel.Win32Exception e) => e.NativeErrorCode is 2 or 3;

    internal static (int ExitCode, string Output) Run(params string[] args)
    {
        var probe = Probe.Value;
        return probe.Outcome switch
        {
            NodeProbeOutcome.Available => RunToEnd(Start(args)),
            NodeProbeOutcome.NotFound => throw new InvalidOperationException("node is not on PATH; the dashboard script tests require it in CI."),
            _ => throw new InvalidOperationException("node is installed but its probe failed: " + probe.Diagnostic),
        };
    }

    private static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start) ?? throw new InvalidOperationException("node did not start");
    }

    private static (int ExitCode, string Output) RunToEnd(Process process)
    {
        using (process)
        {
            // Both streams are drained asynchronously so the timeout below applies even if node hangs.
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ProcessTimeout))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                return (-1, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult() + "\nnode timed out");
            }

            process.WaitForExit();
            return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
    }
}

/// <summary>Fact counterpart of <see cref="NodeTheoryAttribute"/>, with the same skip rule.</summary>
public sealed class NodeFactAttribute : FactAttribute
{
    public NodeFactAttribute()
    {
        Skip = NodeTheoryAttribute.SkipReason;
    }
}

internal enum NodeProbeOutcome
{
    Available,
    NotFound,
    Failed,
}

internal sealed record NodeProbe(NodeProbeOutcome Outcome, string Diagnostic);
