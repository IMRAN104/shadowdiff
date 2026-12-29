using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Dashboard;

/// <summary>
/// Renders the <c>GET /shadowdiff</c> page as a complete server-side HTML document inside the shared
/// Imran Emon brand shell. Progressive enhancement adds a persisted light/dark theme (<c>ie.theme</c>),
/// an English/Bengali interface switch (<c>ie.lang</c>) and pausable in-place refresh every
/// <see cref="RefreshSeconds"/> seconds; without JavaScript the page stays readable and offers a manual
/// refresh link (there is no meta refresh).
/// Every value that originates from traffic (endpoints, paths, JSON values, enum text, attribute keys) is
/// HTML-encoded, and none is ever written into the static <see cref="DashboardScript"/> or
/// <see cref="DashboardStyles"/> blocks.
/// </summary>
public static class DashboardRenderer
{
    /// <summary>Interval of the progressive in-page refresh, in seconds.</summary>
    public const int RefreshSeconds = 5;

    /// <summary>Retained examples longer than this many Unicode scalar values get a disclosure.</summary>
    internal const int ExamplePreviewLength = 120;

    private const string PortfolioUrl = "https://demos.imranemon.xyz/";
    private const string GitHubUrl = "https://github.com/IMRAN104";
    private const string RepositoryUrl = "https://github.com/IMRAN104/shadowdiff";
    private const string DashboardPath = "/shadowdiff";
    private const string StatsPath = "/shadowdiff/stats";

    private const string LogoPath = "M4 5H9V7H7.5V17H9V19H4V17H5.5V7H4ZM11 5H20V7H13V11H19V13H13V17H20V19H11Z";

    private const string Favicon =
        "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'%3E%3Crect width='24' height='24' rx='5' fill='%230F5C5A'/%3E%3Cpath fill='%23FFFFFF' d='"
        + LogoPath + "'/%3E%3C/svg%3E";

    public static string Render(ShadowDiffStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        var html = new StringBuilder(16384);

        html.Append(CultureInfo.InvariantCulture, $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <meta name="theme-color" content="#ffffff" media="(prefers-color-scheme: light)">
            <meta name="theme-color" content="#111827" media="(prefers-color-scheme: dark)">
            <title data-i18n="doc.title">Response comparisons · ShadowDiff</title>
            <link rel="icon" type="image/svg+xml" href="{Favicon}">
            <script>
            {DashboardScript.Bootstrap}
            </script>
            <style>
            {DashboardStyles.Css}
            </style>
            </head>
            <body>
            <a class="skip-link" href="#main" data-i18n="skip">Skip to content</a>

            """);

        RenderHeader(html);
        html.Append(CultureInfo.InvariantCulture,
            $"<main id=\"main\" class=\"container\" tabindex=\"-1\" data-refresh-seconds=\"{RefreshSeconds}\">\n");
        RenderOverview(html, stats);
        html.Append("<div class=\"refresh-region\" data-refresh=\"content\">\n");
        RenderSummaryCards(html, stats);
        RenderPipeline(html, stats);
        RenderDiagnostics(html, stats);
        RenderEndpoints(html, stats);
        html.Append("</div>\n</main>\n");
        RenderFooter(html, stats);

        html.Append(CultureInfo.InvariantCulture, $"""
            <script>
            {DashboardScript.Main}
            </script>
            </body>
            </html>

            """);
        return html.ToString();
    }

    private static void RenderHeader(StringBuilder html)
    {
        html.Append(CultureInfo.InvariantCulture, $"""
            <header class="site-header">
            <div class="container header-inner">
            <div class="brand-lockup">
            <a class="brand" href="{PortfolioUrl}" aria-label="Imran Emon portfolio" data-i18n-aria="brand.portfolio">{LogoSvg(28)}<span class="brand-name">Imran Emon</span></a>
            <span class="brand-divider" aria-hidden="true"></span>
            <a class="product-name" href="{DashboardPath}">ShadowDiff</a>
            </div>
            <nav class="primary-nav" id="primary-nav" aria-label="Main navigation" data-i18n-aria="nav.main">
            <a href="{DashboardPath}" aria-current="page" data-i18n="nav.diagnostics">Diagnostics</a>
            <a href="{StatsPath}" data-i18n="nav.json">View JSON</a>
            </nav>
            <div class="header-actions js-only">
            <label class="sr-only" for="language" data-i18n="language">Language</label>
            <select class="language-select" id="language" name="language">
            <option value="en" lang="en">EN</option>
            <option value="bn" lang="bn">বাংলা</option>
            </select>
            <button class="icon-button" type="button" id="theme-toggle" aria-label="Dark mode" data-i18n-aria="theme.dark" aria-pressed="false"><svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M20.5 14.5A9 9 0 0 1 9.5 3.5A9 9 0 1 0 20.5 14.5Z"/></svg></button>
            </div>
            </div>
            </header>

            """);
    }

    private static void RenderOverview(StringBuilder html, ShadowDiffStats stats)
    {
        html.Append(CultureInfo.InvariantCulture, $"""
            <section class="overview" aria-labelledby="page-title">
            <div class="overview-text">
            <h1 class="page-title" id="page-title" data-i18n="title">Response comparisons</h1>
            <p class="intro" data-i18n="intro">ShadowDiff compares your legacy API (primary) with its rewrite (shadow). Clients receive the legacy response while the rewrite is checked in the background.</p>
            </div>
            <div class="overview-meta">
            <p class="snapshot" data-refresh="snapshot"><span data-i18n="snapshot.updated">Last updated</span> {Time(stats.GeneratedAt)}</p>
            <div class="refresh-controls">
            <span class="refresh-state js-only"><span class="refresh-dot" aria-hidden="true"></span><span id="refresh-label" data-i18n="refresh.auto" data-count="{RefreshSeconds}">Auto-refresh every {RefreshSeconds}s</span></span>
            <button class="btn btn-secondary js-only" type="button" id="refresh-toggle" aria-label="Pause updates" data-i18n-aria="refresh.pause" data-i18n="refresh.pause">Pause updates</button>
            <button class="btn btn-ghost js-only" type="button" id="refresh-retry" data-i18n="refresh.retry" hidden>Retry now</button>
            <p class="refresh-status js-only" id="refresh-status" role="status" aria-live="polite"></p>
            <noscript><p class="noscript-note">Automatic updates are unavailable. <a href="{DashboardPath}">Refresh dashboard</a></p></noscript>
            </div>
            </div>
            </section>

            """);
    }

    private static void RenderSummaryCards(StringBuilder html, ShadowDiffStats stats)
    {
        var c = stats.Counters;
        var comparisons = (decimal)c.Completed + c.Truncated;
        var affected = stats.Endpoints.Count(e => e.WithDiffs > 0);
        var total = stats.Endpoints.Count;

        html.Append("<section aria-labelledby=\"summary-title\">\n<h2 class=\"sr-only\" id=\"summary-title\" data-i18n=\"summary.title\">Summary</h2>\n<dl class=\"summary-grid\">\n");

        html.Append(CultureInfo.InvariantCulture, $"""
            <div class="card stat"><dt>{Icon(IconCompare)}<span data-i18n="summary.comparisons">Comparisons</span></dt><dd class="stat-value numeric">{FormatNumber(comparisons)}</dd><dd class="stat-sub{(c.Truncated > 0 ? " tone-warning" : "")}" data-i18n="summary.stoppedEarly" data-count="{FormatNumber(c.Truncated)}">{FormatNumber(c.Truncated)} stopped early</dd></div>
            <div class="card stat"><dt>{Icon(IconDiff)}<span data-i18n="summary.diffs">Differences found</span></dt><dd class="stat-value numeric{(c.TotalDiffs > 0 ? " tone-warning" : "")}">{FormatNumber(c.TotalDiffs)}</dd><dd class="stat-sub" data-i18n="summary.diffsSub">Across all comparisons</dd></div>

            """);

        if (total == 0)
        {
            html.Append(CultureInfo.InvariantCulture,
                $"<div class=\"card stat\"><dt>{Icon(IconEndpoints)}<span data-i18n=\"summary.endpoints\">Endpoints with drift</span></dt><dd class=\"stat-value numeric\">&mdash;</dd><dd class=\"stat-sub\" data-i18n=\"summary.noEndpoints\">No endpoints yet</dd></div>\n");
        }
        else
        {
            html.Append(CultureInfo.InvariantCulture,
                $"<div class=\"card stat\"><dt>{Icon(IconEndpoints)}<span data-i18n=\"summary.endpoints\">Endpoints with drift</span></dt><dd class=\"stat-value numeric\"><span{(affected > 0 ? " class=\"tone-warning\"" : "")}>{FormatNumber(affected)}</span> <span class=\"stat-denominator\">/ {FormatNumber(total)}</span></dd><dd class=\"stat-sub\" data-i18n=\"summary.endpointsSub\">Of recorded endpoints</dd></div>\n");
        }

        html.Append(CultureInfo.InvariantCulture,
            $"<div class=\"card stat\"><dt>{Icon(IconAlert)}<span data-i18n=\"summary.failed\">Failed jobs</span></dt><dd class=\"stat-value numeric{(c.Failed > 0 ? " tone-danger" : "")}\">{FormatNumber(c.Failed)}</dd><dd class=\"stat-sub\" data-i18n=\"summary.failedSub\">Shadow processing errors</dd></div>\n");

        html.Append("</dl>\n</section>\n");
    }

    private static void RenderPipeline(StringBuilder html, ShadowDiffStats stats)
    {
        var c = stats.Counters;
        html.Append("""
            <section class="card pipeline" aria-labelledby="pipeline-title">
            <div class="pipeline-head">
            <div><h2 class="section-title" id="pipeline-title" data-i18n="pipeline.title">Pipeline health</h2><p class="card-description" data-i18n="pipeline.description">How requests move through the background comparison process.</p></div>

            """);
        RenderQueue(html, stats.Queue);
        html.Append("</div>\n<div class=\"pipeline-groups\">\n");

        RenderGroup(html, "group-processing", "group.processing", "Processing",
            ("metric.enqueued", "Enqueued", c.ShadowJobsEnqueued, null),
            ("metric.completed", "Completed", c.Completed, null),
            ("metric.stoppedEarly", "Stopped early", c.Truncated, "tone-warning"));
        RenderGroup(html, "group-skipped", "group.skipped", "Skipped",
            ("metric.nonIdempotent", "Non-idempotent method", c.SkippedNonIdempotent, null),
            ("metric.oversize", "Body too large", c.SkippedOversize, null),
            ("metric.nonJson", "Non-JSON or encoded response", c.SkippedNonJson, null));
        RenderGroup(html, "group-exceptions", "group.exceptions", "Exceptions",
            ("metric.dropped", "Dropped · queue full", c.Dropped, "tone-danger"),
            ("metric.failed", "Failed jobs", c.Failed, "tone-danger"),
            ("metric.rejected", "Rejected by storage limits", stats.RejectedRecords, "tone-warning"));

        html.Append("""
            </div>
            <details class="pipeline-help" data-key="pipeline-help">
            <summary data-i18n="help.summary">How these counters work</summary>
            <p data-i18n="help.completed">Completed jobs reached the end of their comparison. Stopped early means a comparison reached a configured limit, so more differences may exist.</p>
            <p data-i18n="help.skipped">ShadowDiff skips requests or responses that do not meet its comparison rules. Jobs are dropped when the queue is full. Failed jobs could not finish processing.</p>
            <p data-i18n="help.storage">Storage limits can prevent some endpoint or difference details from being recorded.</p>
            </details>
            </section>

            """);
    }

    private static void RenderGroup(
        StringBuilder html, string id, string key, string title, params (string Key, string Label, long Value, string? PositiveTone)[] metrics)
    {
        html.Append(CultureInfo.InvariantCulture,
            $"<section class=\"pipeline-group\" aria-labelledby=\"{id}\"><h3 class=\"group-title\" id=\"{id}\" data-i18n=\"{key}\">{title}</h3><dl class=\"metric-list\">\n");
        foreach (var (metricKey, label, value, tone) in metrics)
        {
            var toneClass = value > 0 && tone is not null ? " " + tone : string.Empty;
            html.Append(CultureInfo.InvariantCulture,
                $"<div class=\"metric\"><dt data-i18n=\"{metricKey}\">{label}</dt><dd class=\"numeric{toneClass}\">{FormatNumber(value)}</dd></div>\n");
        }

        html.Append("</dl></section>\n");
    }

    private static void RenderQueue(StringBuilder html, QueueStats queue)
    {
        var depth = Math.Max(0, queue.Depth);
        if (queue.Capacity <= 0)
        {
            html.Append(CultureInfo.InvariantCulture,
                $"<div class=\"queue\"><div class=\"queue-row\"><span class=\"queue-label\" data-i18n=\"queue.label\">Queue</span><span class=\"numeric\">{FormatNumber(depth)}</span></div><p class=\"queue-note\" data-i18n=\"queue.unavailable\">Queue capacity unavailable</p></div>\n");
            return;
        }

        var capacity = queue.Capacity;
        var shown = Math.Min(depth, capacity);
        var percent = (long)shown * 100 / capacity;
        var full = depth >= capacity;
        var nearlyFull = !full && (long)depth * 5 >= (long)capacity * 4;
        var stateClass = full ? " queue-full" : nearlyFull ? " queue-warning" : string.Empty;
        var note = full
            ? "<span class=\"queue-note\" data-i18n=\"queue.full\">Queue full</span>"
            : nearlyFull ? "<span class=\"queue-note\" data-i18n=\"queue.nearlyFull\">Queue nearly full</span>" : "<span></span>";

        html.Append(CultureInfo.InvariantCulture, $"""
            <div class="queue{stateClass}">
            <div class="queue-row"><label for="queue-meter" data-i18n="queue.label">Queue</label><span class="numeric">{FormatNumber(depth)} / {FormatNumber(capacity)}</span></div>
            <meter class="queue-meter" id="queue-meter" min="0" max="{capacity.ToString(CultureInfo.InvariantCulture)}" value="{shown.ToString(CultureInfo.InvariantCulture)}">{percent}%</meter>
            <div class="queue-row">{note}<span class="numeric">{percent}%</span></div>
            </div>

            """);
    }

    private static void RenderDiagnostics(StringBuilder html, ShadowDiffStats stats)
    {
        var c = stats.Counters;
        if (stats.RejectedRecords > 0)
        {
            var key = stats.RejectedRecords == 1 ? "banner.storageBody.one" : "banner.storageBody.other";
            var body = stats.RejectedRecords == 1
                ? "1 record was rejected because storage limits were reached. Endpoint details may be incomplete."
                : $"{FormatNumber(stats.RejectedRecords)} records were rejected because storage limits were reached. Endpoint details may be incomplete.";
            Banner(html, "banner-warning", IconAlert, "banner.storageTitle", "Some details could not be stored", key, FormatNumber(stats.RejectedRecords), body);
        }

        if (c.Truncated > 0)
        {
            var key = c.Truncated == 1 ? "banner.incompleteBody.one" : "banner.incompleteBody.other";
            var body = c.Truncated == 1
                ? "1 comparison reached a configured limit. More differences may exist."
                : $"{FormatNumber(c.Truncated)} comparisons reached a configured limit. More differences may exist.";
            Banner(html, "banner-warning", IconAlert, "banner.incompleteTitle", "Some comparisons are incomplete", key, FormatNumber(c.Truncated), body);
        }

        var recorded = stats.Endpoints.Sum(e => (decimal)e.Compared);
        var clean = recorded > 0
            && c.TotalDiffs == 0
            && c.Truncated == 0
            && stats.RejectedRecords == 0
            && stats.Endpoints.All(e => e.WithDiffs == 0 && e.TotalDiffs == 0 && e.Diffs.Count == 0);
        if (clean)
        {
            Banner(html, "banner-success", IconCheck, "banner.cleanTitle", "No drift detected", "banner.cleanBody", null,
                "All recorded comparisons matched under the configured rules.");
        }
    }

    private static void Banner(
        StringBuilder html, string tone, string icon, string titleKey, string title, string bodyKey, string? count, string body)
    {
        var countAttr = count is null ? string.Empty : $" data-count=\"{count}\"";
        html.Append(CultureInfo.InvariantCulture,
            $"<div class=\"banner {tone}\">{Icon(icon, 20)}<div class=\"banner-body\"><p class=\"banner-title\" data-i18n=\"{titleKey}\">{title}</p><p data-i18n=\"{bodyKey}\"{countAttr}>{body}</p></div></div>\n");
    }

    private static void RenderEndpoints(StringBuilder html, ShadowDiffStats stats)
    {
        var examples = stats.ExamplesRetained
            ? $"<div class=\"examples-indicator\">{Icon(IconEye)}<div><strong data-i18n=\"examples.on\">Examples on</strong><span data-i18n=\"examples.onBody\">The latest retained values are shown for each difference.</span></div></div>"
            : $"<div class=\"examples-indicator\">{Icon(IconShield)}<div><strong data-i18n=\"examples.off\">Examples off</strong><span data-i18n=\"examples.offBody\">Response values are not retained. Paths, difference types and counts remain available.</span></div></div>";

        html.Append(CultureInfo.InvariantCulture, $"""
            <section class="endpoints" aria-labelledby="endpoints-title">
            <div class="endpoints-head">
            <div><h2 class="section-title" id="endpoints-title"><span data-i18n="endpoints.title">Endpoints</span> <span class="badge badge-neutral numeric">{FormatNumber(stats.Endpoints.Count)}</span></h2><p class="card-description" data-i18n="endpoints.description">Drift means the rewrite returned a different result from the legacy API.</p></div>
            {examples}
            </div>

            """);

        if (stats.Endpoints.Count == 0)
        {
            RenderEmptyState(html, stats);
        }
        else
        {
            html.Append("<div class=\"endpoint-list\">\n");
            for (var i = 0; i < stats.Endpoints.Count; i++)
            {
                RenderEndpoint(html, stats.Endpoints[i], i, stats.ExamplesRetained);
            }

            html.Append("</div>\n");
        }

        html.Append("</section>\n");
    }

    private static void RenderEndpoint(StringBuilder html, EndpointSnapshot endpoint, int index, bool examplesRetained)
    {
        var truncated = endpoint.Diffs.Any(d => d.Kind == DiffKind.ComparisonTruncated);
        var drift = endpoint.WithDiffs > 0;
        var id = "endpoint-" + index.ToString(CultureInfo.InvariantCulture);

        string status;
        if (endpoint.Compared == 0 && !drift && !truncated)
        {
            status = Badge("badge-neutral", null, "endpoint.noComparisons", "No comparisons yet.");
        }
        else if (drift)
        {
            status = Badge("badge-warning", IconDiamond, "endpoint.drift", "Drift detected");
            if (truncated)
            {
                status += Badge("badge-warning", IconAlert, "endpoint.incompleteShort", "Incomplete");
            }
        }
        else if (truncated)
        {
            status = Badge("badge-warning", IconAlert, "endpoint.incomplete", "Comparison incomplete");
        }
        else
        {
            status = Badge("badge-success", IconCheck, "endpoint.noDrift", "No drift.");
        }

        var (diffKey, diffLabel) = endpoint.TotalDiffs == 1
            ? ("endpoint.difference", "difference")
            : ("endpoint.differences", "differences");

        html.Append(CultureInfo.InvariantCulture, $"""
            <article class="card endpoint" aria-labelledby="{id}" data-endpoint-key="{Encode(endpoint.Endpoint)}">
            <div class="endpoint-head">
            <h3 class="endpoint-title" id="{id}">{EndpointTitle(endpoint.Endpoint)}</h3>
            <div class="endpoint-status">{status}</div>
            </div>
            <p class="endpoint-counts"><span><strong class="numeric">{FormatNumber(endpoint.Compared)}</strong> <span data-i18n="endpoint.compared">compared</span></span><span><strong class="numeric">{FormatNumber(endpoint.WithDiffs)}</strong> <span data-i18n="endpoint.withDrift">with drift</span></span><span><strong class="numeric">{FormatNumber(endpoint.TotalDiffs)}</strong> <span data-i18n="{diffKey}">{diffLabel}</span></span></p>

            html.Append("<div class=\"table-wrap\">\n<table>\n<tr><th>JSON path</th><th>Kind</th><th>Count</th><th>Primary (latest)</th><th>Shadow (latest)</th><th>First seen</th><th>Last seen</th></tr>\n");
            var missingLabel = stats.ExamplesRetained ? "(absent)" : "(not retained)";
            foreach (var d in endpoint.Diffs)
            {
                html.Append(CultureInfo.InvariantCulture,
                    $"<tr><td><code>{Encode(d.Path)}</code></td><td>{d.Kind}</td><td class=\"num\">{d.Count}</td><td><code>{Encode(d.ExamplePrimary ?? missingLabel)}</code></td><td><code>{Encode(d.ExampleShadow ?? missingLabel)}</code></td><td>{Encode(Format(d.FirstSeen))}</td><td>{Encode(Format(d.LastSeen))}</td></tr>\n");
            }

            html.Append("</table>\n</div>\n");
        }

        html.Append(CultureInfo.InvariantCulture,
            $"<p>Rejected by store caps: {stats.RejectedRecords}</p>\n</body>\n</html>\n");
        return html.ToString();
    }

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);

    private static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
}
