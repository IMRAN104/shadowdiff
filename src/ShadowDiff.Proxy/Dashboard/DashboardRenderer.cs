using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;

namespace ShadowDiff.Proxy.Dashboard;

/// <summary>
/// Renders the <c>GET /shadowdiff</c> page: plain server-side HTML, no scripts, refreshed every 5 seconds.
/// Every value that originates from traffic (paths, JSON values) is HTML-encoded.
/// </summary>
public static class DashboardRenderer
{
    public const int RefreshSeconds = 5;

    public static string Render(ShadowDiffStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        var html = new StringBuilder(4096);
        var c = stats.Counters;

        html.Append(CultureInfo.InvariantCulture, $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="refresh" content="{{RefreshSeconds}}">
            <title>ShadowDiff</title>
            <style>
            body { font-family: system-ui, sans-serif; margin: 2rem; color: #222; }
            .table-wrap { overflow-x: auto; -webkit-overflow-scrolling: touch; margin-bottom: 1.5rem; max-width: 100%; }
            table { border-collapse: collapse; }
            th, td { border: 1px solid #ccc; padding: .3rem .6rem; text-align: left; vertical-align: top; }
            th { background: #f3f3f3; }
            td.num { text-align: right; }
            code { font-size: .9em; }
            h3 { overflow-wrap: anywhere; }
            .ok { color: #2a7a2a; }
            @media (max-width: 640px) { body { margin: 1rem; } }
            </style>
            </head>
            <body>
            <h1>ShadowDiff</h1>
            <p>Generated {{Encode(Format(stats.GeneratedAt))}} &middot; auto-refresh {{RefreshSeconds}}s &middot; <a href="/shadowdiff/stats">JSON</a></p>
            <h2>Pipeline</h2>
            <div class="table-wrap">
            <table>
            <tr><th>Enqueued</th><th>Dropped (queue full)</th><th>Skipped non-idempotent</th><th>Skipped oversize</th><th>Skipped non-JSON</th><th>Completed</th><th>Truncated (over budget)</th><th>Failed</th><th>Total diffs</th><th>Queue</th></tr>
            <tr><td class="num">{{c.ShadowJobsEnqueued}}</td><td class="num">{{c.Dropped}}</td><td class="num">{{c.SkippedNonIdempotent}}</td><td class="num">{{c.SkippedOversize}}</td><td class="num">{{c.SkippedNonJson}}</td><td class="num">{{c.Completed}}</td><td class="num">{{c.Truncated}}</td><td class="num">{{c.Failed}}</td><td class="num">{{c.TotalDiffs}}</td><td class="num">{{stats.Queue.Depth}} / {{stats.Queue.Capacity}}</td></tr>
            </table>
            </div>
            <h2>Endpoints</h2>

            """);

        if (stats.Endpoints.Count == 0)
        {
            html.Append("<p>No comparisons yet.</p>\n");
        }

        foreach (var endpoint in stats.Endpoints)
        {
            html.Append(CultureInfo.InvariantCulture,
                $"<h3><code>{Encode(endpoint.Endpoint)}</code></h3>\n<p>{endpoint.Compared} compared, {endpoint.WithDiffs} with drift, {endpoint.TotalDiffs} diffs</p>\n");

            if (endpoint.Diffs.Count == 0)
            {
                html.Append("<p class=\"ok\">No drift.</p>\n");
                continue;
            }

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
