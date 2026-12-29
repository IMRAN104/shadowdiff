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

    /// <summary>At most this many endpoint cards are rendered; the rest are reachable through the JSON stats.</summary>
    internal const int MaxRenderedEndpoints = 100;

    /// <summary>
    /// At most this many difference rows (truncation markers included) are rendered across the whole page,
    /// which keeps the document bounded however large a supported snapshot gets.
    /// </summary>
    internal const int MaxRenderedDiffRows = 1000;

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

        // Success needs completed comparisons that account for every recorded one. The worker stores a
        // result before counting it, so a snapshot can briefly hold recorded comparisons that the
        // counters (and the Comparisons card) do not show yet; that state is not reported as clean.
        var recorded = stats.Endpoints.Sum(e => (decimal)e.Compared);
        var comparisons = (decimal)c.Completed + c.Truncated;
        var clean = recorded > 0
            && comparisons > 0
            && comparisons >= recorded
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
            html.Append("</section>\n");
            return;
        }

        // Endpoints render in snapshot order until either budget runs out. The list is built in a
        // separate buffer so the omission notice, which needs the final counts, can precede it.
        var list = new StringBuilder();
        var rowBudget = MaxRenderedDiffRows;
        var shownEndpoints = 0;
        long shownRows = 0;
        for (var i = 0; i < stats.Endpoints.Count && i < MaxRenderedEndpoints; i++)
        {
            var endpoint = stats.Endpoints[i];
            if (rowBudget == 0 && endpoint.Diffs.Count > 0)
            {
                break;
            }

            var rendered = RenderEndpoint(list, endpoint, i, stats.ExamplesRetained, rowBudget);
            shownEndpoints++;
            shownRows += rendered;
            rowBudget -= rendered;
            if (rendered < endpoint.Diffs.Count)
            {
                break;
            }
        }

        var totalRows = stats.Endpoints.Sum(e => (long)e.Diffs.Count);
        RenderLimitNotice(html, shownEndpoints, stats.Endpoints.Count, shownRows, totalRows);
        html.Append("<div class=\"endpoint-list\">\n");
        html.Append(list);
        html.Append("</div>\n</section>\n");
    }

    /// <summary>Explains, with shown and recorded counts, that part of the snapshot is only in the JSON stats.</summary>
    private static void RenderLimitNotice(StringBuilder html, int shownEndpoints, int totalEndpoints, long shownRows, long totalRows)
    {
        var endpointsOmitted = shownEndpoints < totalEndpoints;
        var rowsOmitted = shownRows < totalRows;
        if (!endpointsOmitted && !rowsOmitted)
        {
            return;
        }

        html.Append("<div class=\"limit-note\" data-render-limit=\"\"><p class=\"limit-note-title\" data-i18n=\"limit.title\">Only part of the snapshot is shown</p>");
        if (endpointsOmitted)
        {
            AppendCounted(html, "limit.endpoints", shownEndpoints, totalEndpoints,
                $"Showing {FormatNumber(shownEndpoints)} of {FormatNumber(totalEndpoints)} endpoints.");
        }

        if (rowsOmitted)
        {
            AppendCounted(html, "limit.rows", shownRows, totalRows,
                $"Showing {FormatNumber(shownRows)} of {FormatNumber(totalRows)} difference rows.");
        }

        html.Append(CultureInfo.InvariantCulture,
            $"<p><span data-i18n=\"limit.json\">Full data for every endpoint is available in View JSON:</span> <a href=\"{StatsPath}\" data-focus-key=\"limit-json\"><code lang=\"en\" dir=\"ltr\">{StatsPath}</code></a></p></div>\n");
    }

    private static void AppendCounted(StringBuilder html, string key, long shown, long total, string english) =>
        html.Append(CultureInfo.InvariantCulture,
            $"<p data-i18n=\"{key}\" data-count=\"{FormatNumber(shown)}\" data-total=\"{FormatNumber(total)}\">{english}</p>");

    /// <summary>Renders one endpoint card with at most <paramref name="rowBudget"/> rows; returns the rows rendered.</summary>
    private static int RenderEndpoint(StringBuilder html, EndpointSnapshot endpoint, int index, bool examplesRetained, int rowBudget)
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

            """);

        if (truncated)
        {
            html.Append("<div class=\"incomplete-note\"><strong data-i18n=\"endpoint.stoppedTitle\">Comparison stopped early</strong><span data-i18n=\"endpoint.stoppedBody\">A comparison limit was reached. Additional differences may exist.</span></div>\n");
        }

        var realRows = endpoint.Diffs.Where(d => d.Kind != DiffKind.ComparisonTruncated).ToList();
        if (drift && realRows.Count == 0)
        {
            html.Append("<p class=\"endpoint-note\" data-i18n=\"endpoint.detailsUnavailable\">Differences were detected, but their details are unavailable.</p>\n");
        }

        var rendered = 0;
        if (endpoint.Diffs.Count > 0)
        {
            rendered = RenderDiffTable(html, endpoint, realRows, examplesRetained, rowBudget);
        }

        var omitted = endpoint.Diffs.Count - rendered;
        if (omitted > 0)
        {
            var key = omitted == 1 ? "endpoint.rowsOmitted.one" : "endpoint.rowsOmitted.other";
            var body = omitted == 1
                ? "1 more difference row for this endpoint is not shown."
                : $"{FormatNumber(omitted)} more difference rows for this endpoint are not shown.";
            html.Append(CultureInfo.InvariantCulture,
                $"<p class=\"endpoint-note limit-note-row\" data-i18n=\"{key}\" data-count=\"{FormatNumber(omitted)}\">{body}</p>\n");
        }

        html.Append("</article>\n");
        return rendered;
    }

    private static string EndpointTitle(string endpoint)
    {
        var space = endpoint.IndexOf(' ', StringComparison.Ordinal);
        if (space > 0 && space < endpoint.Length - 1 && space <= 16 && IsMethod(endpoint.AsSpan(0, space)))
        {
            return $"<span class=\"method\" lang=\"en\" dir=\"ltr\">{Encode(endpoint[..space])}</span> <span class=\"endpoint-path\" lang=\"en\" dir=\"ltr\">{Encode(endpoint[(space + 1)..])}</span>";
        }

        return $"<span class=\"endpoint-path\" lang=\"en\" dir=\"ltr\">{Encode(endpoint)}</span>";
    }

    private static bool IsMethod(ReadOnlySpan<char> value)
    {
        foreach (var ch in value)
        {
            if (ch is < 'A' or > 'Z')
            {
                return false;
            }
        }

        return true;
    }

    private static int RenderDiffTable(
        StringBuilder html, EndpointSnapshot endpoint, List<DiffAggregateSnapshot> realRows, bool examplesRetained, int rowBudget)
    {
        if (rowBudget <= 0)
        {
            return 0;
        }

        var caption = examplesRetained
            ? "<caption data-i18n=\"table.captionOn\">Latest examples · All times UTC</caption>"
            : "<caption data-i18n=\"table.captionOff\">Recorded differences · All times UTC</caption>";

        html.Append(CultureInfo.InvariantCulture, $"""
            <div class="table-wrap">
            <table class="diff-table" role="table">
            {caption}
            <colgroup><col class="col-path"><col class="col-kind"><col class="col-count"><col class="col-example"><col class="col-example"><col class="col-time"><col class="col-time"></colgroup>
            <thead role="rowgroup"><tr role="row"><th scope="col" role="columnheader" data-i18n="col.path">JSON path</th><th scope="col" role="columnheader" data-i18n="col.kind">Difference</th><th scope="col" role="columnheader" class="num" data-i18n="col.count">Count</th><th scope="col" role="columnheader" data-i18n="col.legacy">Legacy (primary)</th><th scope="col" role="columnheader" data-i18n="col.rewrite">Rewrite (shadow)</th><th scope="col" role="columnheader" data-i18n="col.first">First seen</th><th scope="col" role="columnheader" data-i18n="col.last">Last seen</th></tr></thead>
            <tbody role="rowgroup">

            """);

        var rendered = 0;
        foreach (var diff in realRows)
        {
            if (rendered == rowBudget)
            {
                break;
            }

            RenderDiffRow(html, endpoint.Endpoint, diff, examplesRetained);
            rendered++;
        }

        foreach (var marker in endpoint.Diffs.Where(d => d.Kind == DiffKind.ComparisonTruncated))
        {
            if (rendered == rowBudget)
            {
                break;
            }

            RenderTruncationMarker(html, marker);
            rendered++;
        }

        html.Append("</tbody>\n</table>\n</div>\n");
        return rendered;
    }

    private static void RenderDiffRow(StringBuilder html, string endpoint, DiffAggregateSnapshot diff, bool examplesRetained)
    {
        // With examples off nothing from a response body reaches the page, whatever the snapshot holds.
        if (!examplesRetained)
        {
            diff = diff with { ExamplePrimary = null, ExampleShadow = null };
        }

        var missingLabel = examplesRetained ? "(absent)" : "(not retained)";
        var (badgeClass, labelKey, label) = GetKindPresentation(diff);
        var keyBase = endpoint + " | " + diff.Path + " | " + diff.Kind;

        html.Append(CultureInfo.InvariantCulture, $"""
            <tr role="row" data-row-key="{Encode(RowKey(diff))}"><td role="cell" class="cell-path">{CellLabel("col.path", "JSON path")}<code class="path" lang="en" dir="ltr">{Encode(diff.Path)}</code></td><td role="cell" class="cell-kind">{CellLabel("col.kind", "Difference")}<div class="kind">{Badge(badgeClass, null, labelKey, label)}<code class="kind-enum" lang="en" dir="ltr">{Encode(diff.Kind.ToString())}</code></div></td><td role="cell" class="num cell-count">{CellLabel("col.count", "Count")}<span class="numeric">{FormatNumber(diff.Count)}</span></td><td role="cell" class="cell-legacy">{CellLabel("col.legacy", "Legacy (primary)")}{RenderExample(diff.ExamplePrimary, missingLabel, keyBase + " | primary")}</td><td role="cell" class="cell-rewrite">{CellLabel("col.rewrite", "Rewrite (shadow)")}{RenderExample(diff.ExampleShadow, missingLabel, keyBase + " | shadow")}</td><td role="cell" class="cell-first">{CellLabel("col.first", "First seen")}{Time(diff.FirstSeen)}</td><td role="cell" class="cell-last">{CellLabel("col.last", "Last seen")}{Time(diff.LastSeen)}</td></tr>

            """);
    }

    private static void RenderTruncationMarker(StringBuilder html, DiffAggregateSnapshot marker)
    {
        // The primary side of a marker carries the exceeded budget's name (kept even with examples off).
        // It is diagnostic information, never shown as a legacy response value.
        var budget = marker.ExamplePrimary;
        string reason = budget switch
        {
            nameof(ComparisonTruncationReason.MaxDiffs) => BudgetReason(budget, "Maximum number of differences reached."),
            nameof(ComparisonTruncationReason.MaxOutputBytes) => BudgetReason(budget, "Maximum comparison output size reached."),
            nameof(ComparisonTruncationReason.MaxTraversalSteps) => BudgetReason(budget, "Maximum comparison work reached."),
            _ => "<span data-i18n=\"budget.generic\">Comparison limit reached.</span>",
        };

        html.Append(CultureInfo.InvariantCulture, $"""
            <tr role="row" class="row-truncated" data-row-key="{Encode(RowKey(marker))}"><td role="cell" class="cell-path">{CellLabel("col.path", "JSON path")}<code class="path" lang="en" dir="ltr">{Encode(marker.Path)}</code></td><td role="cell" class="cell-kind">{CellLabel("col.kind", "Difference")}<div class="kind">{Badge("badge-warning", IconAlert, "kind.truncated", "Comparison incomplete")}<code class="kind-enum" lang="en" dir="ltr">{Encode(marker.Kind.ToString())}</code></div></td><td role="cell" class="num cell-count">{CellLabel("col.count", "Count")}<span class="numeric">{FormatNumber(marker.Count)}</span></td><td role="cell" class="cell-reason" colspan="2">{CellLabel("col.reason", "Reason")}<div class="truncation-reason">{reason}<span data-i18n="budget.more">Additional differences may exist.</span></div></td><td role="cell" class="cell-first">{CellLabel("col.first", "First seen")}{Time(marker.FirstSeen)}</td><td role="cell" class="cell-last">{CellLabel("col.last", "Last seen")}{Time(marker.LastSeen)}</td></tr>

            """);
    }

    /// <summary>Stable difference key within an endpoint: path and kind, as the store aggregates them.</summary>
    private static string RowKey(DiffAggregateSnapshot diff) => diff.Path + " | " + diff.Kind;

    private static string BudgetReason(string budget, string explanation) =>
        $"<span><span data-i18n=\"budget.limit\">Limit reached:</span> <code lang=\"en\" dir=\"ltr\">{Encode(budget)}</code></span><span data-i18n=\"budget.{Encode(budget)}\">{explanation}</span>";

    private static string RenderExample(string? value, string missingLabel, string key)
    {
        if (value is null)
        {
            return $"<code class=\"example example-missing\" lang=\"en\" dir=\"ltr\">{Encode(missingLabel)}</code>";
        }

        var preview = new StringBuilder();
        var runes = 0;
        var isLong = false;
        foreach (var rune in value.EnumerateRunes())
        {
            if (runes++ == ExamplePreviewLength)
            {
                isLong = true;
                break;
            }

            preview.Append(rune.ToString());
        }

        if (!isLong)
        {
            return $"<code class=\"example\" lang=\"en\" dir=\"ltr\">{Encode(value)}</code>";
        }

        return $"<details class=\"example-long\" data-key=\"{Encode(key)}\"><summary><code class=\"example example-preview\" lang=\"en\" dir=\"ltr\">{Encode(preview.ToString())}&hellip;</code><span class=\"show-full\" data-i18n=\"example.showFull\">Show full value</span></summary><code class=\"example\" lang=\"en\" dir=\"ltr\">{Encode(value)}</code></details>";
    }

    private static void RenderEmptyState(StringBuilder html, ShadowDiffStats stats)
    {
        var body = stats.Counters.Failed > 0
            ? "<p data-i18n=\"empty.failed\">Shadow jobs have failed before comparison results could be recorded. Check the rewrite service and proxy logs.</p>\n"
            : "<p><span data-i18n=\"empty.body\">Send a request through the proxy to compare your legacy API with its rewrite.</span><span class=\"auto-claim\"> <span data-i18n=\"empty.auto\">Results will appear here automatically.</span></span></p>\n<p data-i18n=\"empty.support\">ShadowDiff checks eligible requests in the background.</p>\n";

        html.Append(CultureInfo.InvariantCulture, $"""
            <div class="card empty-state">
            <svg width="40" height="40" viewBox="0 0 40 40" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><rect x="4" y="8" width="13" height="24" rx="3"/><rect x="23" y="8" width="13" height="24" rx="3"/><path d="M8 15H13M8 20H13M8 25H11M27 15H32M27 20H32M27 25H30"/></svg>
            <h3 class="empty-title" data-i18n="empty.title">No comparisons yet.</h3>
            {body}<p class="manual-refresh"><a href="{DashboardPath}" data-focus-key="manual-refresh" data-i18n="empty.refresh">Refresh dashboard</a></p>
            </div>

            """);
    }

    private static void RenderFooter(StringBuilder html, ShadowDiffStats stats)
    {
        var year = stats.GeneratedAt.UtcDateTime.Year.ToString(CultureInfo.InvariantCulture);
        html.Append(CultureInfo.InvariantCulture, $"""
            <footer class="site-footer">
            <div class="container footer-inner">
            <div class="footer-top">
            <a class="footer-brand" href="{PortfolioUrl}">{LogoSvg(24)}<span class="footer-identity"><strong>Imran Emon</strong><span data-i18n="footer.descriptor">Senior .NET Engineer</span></span></a>
            <nav class="footer-links" aria-label="Footer" data-i18n-aria="footer.nav">
            <a href="{PortfolioUrl}" data-i18n="footer.portfolio">Portfolio</a>
            <a href="{GitHubUrl}">GitHub</a>
            <a href="{RepositoryUrl}" data-i18n="footer.repo">ShadowDiff repository</a>
            </nav>
            </div>
            <p class="footer-note" data-i18n="footer.note">ShadowDiff · Statistics are held in memory and reset when the proxy restarts. All times UTC.</p>
            <div class="footer-bottom"><small>&copy; {year} Imran Emon</small><small>ShadowDiff</small></div>
            </div>
            </footer>

            """);
    }

    /// <summary>Fixed label and badge class per kind; never derived from traffic.</summary>
    private static (string BadgeClass, string Key, string Label) GetKindPresentation(DiffAggregateSnapshot diff) => diff.Kind switch
    {
        DiffKind.ValueMismatch when IsHttpStatus(diff.ExamplePrimary) && IsHttpStatus(diff.ExampleShadow)
            => ("badge-warning", "kind.httpStatus", "HTTP status differs"),
        DiffKind.ValueMismatch => ("badge-warning", "kind.value", "Value differs"),
        DiffKind.TypeMismatch => ("badge-info", "kind.type", "Different types"),
        DiffKind.MissingInShadow => ("badge-danger", "kind.missing", "Missing in rewrite"),
        DiffKind.ExtraInShadow => ("badge-accent", "kind.extra", "Only in rewrite"),
        DiffKind.ArrayLengthMismatch => ("badge-info", "kind.arrayLength", "Array length differs"),
        DiffKind.NullMismatch => ("badge-warning", "kind.null", "Null on one side"),
        DiffKind.ComparisonTruncated => ("badge-warning", "kind.truncated", "Comparison incomplete"),
        _ => ("badge-neutral", "kind.other", "Other difference"),
    };

    /// <summary>Matches <c>^HTTP \d{3}$</c> (ASCII digits), the worker's status-mismatch example format.</summary>
    private static bool IsHttpStatus(string? value) =>
        value is { Length: 8 }
        && value.StartsWith("HTTP ", StringComparison.Ordinal)
        && char.IsAsciiDigit(value[5]) && char.IsAsciiDigit(value[6]) && char.IsAsciiDigit(value[7]);

    private static string Badge(string badgeClass, string? icon, string key, string label) =>
        icon is null
            ? $"<span class=\"badge {badgeClass}\" data-i18n=\"{key}\">{label}</span>"
            : $"<span class=\"badge {badgeClass}\">{Icon(icon, 14)}<span data-i18n=\"{key}\">{label}</span></span>";

    private static string CellLabel(string key, string label) =>
        $"<span class=\"cell-label\" aria-hidden=\"true\" data-i18n=\"{key}\">{label}</span>";

    private static string Time(DateTimeOffset value) =>
        $"<time class=\"numeric\" lang=\"en\" dir=\"ltr\" datetime=\"{Encode(FormatIso(value))}\">{Encode(FormatTimestamp(value))}</time>";

    private static string LogoSvg(int size) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" aria-hidden=\"true\" focusable=\"false\"><rect width=\"24\" height=\"24\" rx=\"5\" fill=\"var(--logo-bg, #0F5C5A)\"/><path fill=\"var(--logo-fg, #FFFFFF)\" d=\"{LogoPath}\"/></svg>";

    private static string Icon(string paths, int size = 18) =>
        $"<svg width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\" focusable=\"false\">{paths}</svg>";

    private const string IconCompare = "<path d=\"M7 4V20M17 4V20M4 8H10M14 16H20\"/>";
    private const string IconDiff = "<path d=\"M12 4V10M9 7H15M9 17H15\"/><rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"3\"/>";
    private const string IconEndpoints = "<path d=\"M4 6H20M4 12H20M4 18H14\"/>";
    private const string IconAlert = "<path d=\"M12 3L22 20H2Z\"/><path d=\"M12 10V14M12 17V17.5\"/>";
    private const string IconCheck = "<path d=\"M5 12.5L10 17.5L19 7\"/>";
    private const string IconDiamond = "<path d=\"M12 3L21 12L12 21L3 12Z\"/>";
    private const string IconEye = "<path d=\"M2 12C4.5 7 8 5 12 5S19.5 7 22 12C19.5 17 16 19 12 19S4.5 17 2 12Z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>";
    private const string IconShield = "<path d=\"M12 3L20 6V12C20 16.5 16.5 20 12 21C7.5 20 4 16.5 4 12V6Z\"/>";

    private static string FormatNumber(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string FormatNumber(decimal value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    private static string FormatIso(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
