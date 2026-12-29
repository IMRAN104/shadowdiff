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
