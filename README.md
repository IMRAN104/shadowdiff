# ShadowDiff

A .NET 10 reverse proxy for migrations. It serves live traffic from your legacy service, mirrors the safe (idempotent) requests to the rewritten service in the background, diffs the two JSON responses semantically, and tells you which fields drift, on which endpoint, how often, with example values. You see the drift before users are moved to the new version.

**Live demo:** [wake page](https://fcho4mcew4r6qzguudpxykah3e0orhjn.lambda-url.ap-southeast-2.on.aws/) then https://shadowdiff.demos.imranemon.xyz/shadowdiff (any user name, password `demo-diagnostics-key`)

The demo server sleeps when idle to save cost, so press the wake button first and give it a minute.

Built on [YARP](https://github.com/microsoft/reverse-proxy) and `System.Text.Json`. No code changes in either service.

## The problem

Rewrites drift. A .NET Framework service is ported to .NET 10, a monolith endpoint is moved to a new service, a stored procedure becomes LINQ. The new code passes its tests, and the tests were written by the people who wrote the new code, from their understanding of what the old code does. The gaps sit exactly where that understanding was wrong:

- a total that is now rounded (`42.75` becomes `43`),
- a "no value" that used to be `null` and is now `""`, which breaks a client that checks `=== null`,
- a list that comes back in a different order because the new query has no `ORDER BY`,
- a field that disappeared because a DTO was rebuilt by hand.

Contract tests and snapshot tests only cover the inputs someone thought to write down. Production traffic covers the inputs that actually occur. ShadowDiff compares the old and new service on that real traffic, field by field, without the new service ever answering a user.

## How it works

```mermaid
flowchart LR
    C[Client] -->|request| P

    subgraph P[ShadowDiff proxy]
        direction LR
        Y[YARP pipeline] --> T[Tee middleware]
        T -->|TryEnqueue, never awaits| Q[(Bounded channel<br/>capacity 100, DropWrite)]
        Q --> W[ShadowWorker<br/>BackgroundService]
        W --> D[JsonDiffEngine]
        D --> S[(In-memory diff store)]
        S --> API["/shadowdiff/stats (JSON)"]
        S --> UI["/shadowdiff (dashboard)"]
    end

    T -->|forwarded as normal| L[Legacy service]
    L -->|primary response, returned to client| C
    W -->|same GET / HEAD / OPTIONS| R[Rewrite service]
```

1. **Proxy.** A YARP catch-all route forwards every request to the `legacy` cluster. The client always gets the legacy response.
2. **Tee.** `ShadowTeeMiddleware` runs inside the YARP pipeline. For a shadowed method it wraps the request body stream so bytes are copied (up to the cap) as YARP reads them for forwarding, with no read-ahead, wraps the response stream so bytes are written through to the client and copied (up to the cap) on the way, and after the primary response completes builds a `ShadowJob` and calls `ShadowQueue.TryEnqueue`. That call is synchronous and never waits.
3. **Queue.** `ShadowQueue` wraps `Channel.CreateBounded<ShadowJob>` with `BoundedChannelFullMode.DropWrite` and a single reader. When the queue is full the new job is dropped and counted under `dropped`.
4. **Worker.** `ShadowWorker` (`BackgroundService`) reads the channel with `await foreach`, replays the request against the rewrite service with the same method, path, query, body and an allow-list of headers, and diffs the two bodies.
5. **Diff.** `JsonDiffEngine` (in `ShadowDiff.Core`, no ASP.NET dependency) walks both documents and reports diffs at JSON paths such as `$.total` or `$.items[2].name`, after applying the configured rules.
6. **Store and report.** `InMemoryDiffStore` aggregates diffs per endpoint (numeric and GUID path segments are normalized to `{id}`, so `/orders/1` and `/orders/2` aggregate as `GET /orders/{id}`) and per (JSON path, kind), with counts, first and last seen, and the latest example values. `GET /shadowdiff/stats` returns it as JSON and `GET /shadowdiff` renders a server-side HTML dashboard: summary cards, pipeline health with a queue meter, per-endpoint difference tables (plain-language kind labels next to the exact enum names, truncation markers shown as incomplete comparisons) and storage-limit warnings. It uses the shared Imran Emon brand header and footer, a light/dark theme saved in `localStorage` (`ie.theme`), an English/Bengali interface switch (`ie.lang`; enum names, paths, numbers and UTC timestamps stay in English), and an in-place refresh every 5 seconds that can be paused and backs off on errors. Without JavaScript the page stays readable and offers a manual refresh link; there is no meta refresh and no external asset.

### Diff kinds

| Kind | Meaning | Example |
|---|---|---|
| `ValueMismatch` | Same JSON type, different value | `$.total`: `42.75` vs `43` |
| `TypeMismatch` | Different JSON types | `$.id`: `1` vs `"1"` |
| `MissingInShadow` | Property present in primary only | `$.discount` |
| `ExtraInShadow` | Property present in shadow only | `$.debugInfo` |
| `ArrayLengthMismatch` | Arrays of different length | `$.items`: 3 vs 2 |
| `NullMismatch` | `null` on one side, non-null on the other | `$.couponCode`: `null` vs `""` |
| `ComparisonTruncated` | Not a document difference: a per-comparison budget stopped the walk (see below) | `$`: `MaxDiffs` |

An HTTP status mismatch (for example 200 vs 500) is recorded as one `ValueMismatch` at `$` with values `HTTP 200` and `HTTP 500`, and the bodies are not compared. Statuses are compared first: the mismatch is reported whatever either body's size, encoding or media type, so a legacy HTML 500 that becomes a JSON 200, or a JSON 200 that becomes an oversized 500, still shows up and counts as `completed`. The body skips (`skippedOversize`, `skippedNonJson`) apply only when the statuses are equal. A `HEAD` response is compared on status alone; its advertised `Content-Length` is not treated as an oversized body.

If the shadow response's body cannot be read at all (connection reset, malformed chunked framing, a read that fails mid-body), the status that did arrive is still used: a status mismatch is recorded and counted as above. When the statuses are equal there is nothing to compare, so the job ends in the outcome the primary's body already determined: `skippedNonJson` if the primary was not JSON, `skippedOversize` if it exceeded the cap — and otherwise counts as `failed`, because the shadow call did not deliver a comparable response. The read failure is logged at Warning with its exception (path only, never the query string) rather than being silently swallowed.

### Comparison budget

The worker shares the proxy process, so one comparison must not be able to exhaust its memory. A body cap alone does not bound the output: a wide document with long shared property names repeats that prefix in every reported path. Each comparison therefore has a budget, set by `MaxDiffsPerComparison` (default 1,000 diffs), `MaxComparisonOutputBytes` (default 1 MiB of path and example text, counted as UTF-16 bytes) and `MaxComparisonSteps` (default 2,000,000 visited nodes, including canonicalization, raw-form tie-breaking of canonically tied order-insensitive elements, and example rendering). The budget is checked before each path or example string is built. Example values are written by a bounded writer that stops at 256 characters, so a large subtree is never fully serialized.

When a budget is exceeded the walk stops. The diffs found so far are kept and a final `ComparisonTruncated` sentinel entry at `$` names the budget. That sentinel is appended outside `MaxDiffsPerComparison` and `MaxComparisonOutputBytes` (so a truncated comparison has at most `MaxDiffsPerComparison + 1` entries and even a 1-byte output budget still reports truncation). The job counts under `truncated` instead of `completed`, so a partial comparison is never presented as a complete one. In the library, `JsonComparisonResult.IsTruncated` and `TruncationReason` report the same thing, and `IsEquivalent` is false for a truncated comparison.

## The hard parts

### Backpressure: the primary path must never wait for the shadow

The shadow service is the one under test, so it is the one most likely to be slow or down. If shadowing can slow the primary path, the tool causes the outage it was meant to prevent. The design rules:

- The request path never waits for shadow work: queue admission is a non-blocking `TryEnqueue`, and every shadow HTTP call happens on the worker. There is no `await` on shadow work anywhere in the request path. The request path does still pay for shadowing: it copies request and response bytes as they stream (allocations up to `MaxBodyBytes` per side), builds the job, and shares the process's GC, CPU and thread pool with the worker (see [Performance](#performance)).
- The queue is bounded (default capacity 100). An unbounded queue would turn a slow shadow into memory growth in the proxy.
- When the queue is full, the **new** job is dropped (`DropWrite`), not the request delayed. `BoundedChannelFullMode.Wait` would block producers, which is the thing to avoid. Drops are counted, so the stats show how much traffic was actually compared.
- One subtlety: with `DropWrite`, `ChannelWriter.TryWrite` returns `true` even when it dropped the item. `ShadowQueue` counts drops in the channel's `itemDropped` callback (invoked synchronously inside `TryWrite`) so the count is exact. A test runs 8 concurrent writers × 5,000 writes against a full queue and checks the accounting adds up.
- The worker catches exceptions per job (counted as `failed`) and keeps going. Each shadow call runs under one deadline, `ShadowTimeout` (default 10 s), that covers the send, the response headers and every body read, so a rewrite that sends headers and then stalls its body is cut off and counted as `failed` instead of holding the single worker. Shadow calls have their own `HttpClient`, no redirects, no cookies.
- Only the post-forward step (building the job and calling `TryEnqueue`) has a catch-all: a failure there is logged and swallowed, since the primary response is already sent. Exceptions from the real proxy pipeline, including while the capture streams are being read or written, propagate normally.

### Semantic diff instead of text diff

Two JSON documents can be byte-different and mean the same thing (`1` vs `1.0`, key order, whitespace), and byte-identical apart from one field that matters. The engine compares structure:

- Objects are compared by key, reported in a deterministic order. Arrays are compared by index; a length difference is reported once at the array path and the common prefix is still compared.
- Numbers are compared exactly from their JSON token text, as sign, significand and base-10 exponent, so `1` equals `1.0` and `1e0`. This holds for every valid JSON number, including values beyond the `decimal` and `double` ranges: `1e400` and `2e400` differ, and `1e-400` is not zero. The work is bounded by the token's digit count, not by the exponent's size. An optional absolute tolerance treats close values as equal; the tolerance itself is a non-negative `decimal` (so at most about 7.9e28, with 28–29 significant digits), and the `|primary - shadow| <= tolerance` check is exact at any magnitude of the compared values.
- `null` vs missing is a `MissingInShadow`; `null` vs `""` is a `NullMismatch`. Those are different bugs for a client.
- Parsing uses `JsonDocument` with a depth limit (64) and a recursion guard, so hostile or deeply nested input cannot blow the stack. Duplicate keys resolve last-value-wins, the same as JavaScript's `JSON.parse`. Parse failures are reported separately from diffs.

### Noise

Real responses contain values that legitimately differ on every call: timestamps, request ids, trace ids. If those show up as drift, people stop reading the report. Rules are configuration, applied before recursion:

- **Ignored paths**: exact (`$.meta.timestamp`), subtree (`$.meta` ignores everything below it), and wildcards (`$.items[*].id`, `$.*.timestamp`). Array indices are normalized to `[*]` when matching.
- **Order-insensitive arrays**: for configured paths the elements are paired by a maximum matching, duplicates included, so the result does not depend on element order. Exact matches (canonical JSON: key order and number formatting normalized, ignored sub-paths excluded) are paired first. With a numeric tolerance, augmenting-path matching then pairs elements that are equal within the tolerance and may re-pair the exact ones, so `[1, 2]` vs `[2.05, 1.05]` at tolerance `0.1` reports nothing. The matching charges the `MaxComparisonSteps` budget, so an adversarial array truncates the comparison instead of hanging. Elements still unmatched are sorted on both sides by canonical form (ties broken by raw JSON text, then index) and paired deterministically: each primary leftover takes the remaining shadow leftover whose speculative comparison produces the fewest diffs (preferring a type/null mismatch on ties; when the initial product of primary and shadow leftover counts exceeds 256, speculation is skipped up front and leftovers are paired directly in canonical order), then each pair is diffed field by field at the primary element's index; any left over are reported as missing or extra, and a length mismatch is still reported. A rule that names a concrete index beneath an order-insensitive array (for example ignoring `$.items[0].etag` while `$.items` is order-insensitive) is ambiguous and rejected at startup. The check covers ignored, redacted and order-insensitive patterns, wildcards included. The part of the pattern before each `[n]` is compared segment by segment with every order-insensitive pattern of the same length. If every pair is compatible (the same property name, `*` on either side, or two indices other than two different `[n]`), the rule is rejected. With `$.items` order-insensitive, `$.*[0].v` is rejected; `$.*[*].v`, `$.other[0].v` and `$.items[*].sub[2].v` (its `[2]` indexes `$.items[*].sub`) are accepted.
- **Numeric tolerance**: absolute, `0` (exact) by default; see the numeric domain above.

The demo ships with `$.meta.timestamp` and `$.meta.requestId` ignored, which is why its 3 real bugs are the only thing that shows up.

## Isn't this Diffy / Scientist?

Same idea, different place to run it. Credit where it is due:

- **[Diffy](https://github.com/opendiffy/diffy)** (originally from Twitter) is the closest relative: a proxy that sends traffic to a candidate and to two instances of the known-good version, and treats differences between the two known-good instances as noise. It runs on the JVM and is a separate service to operate.
- **[Scientist](https://github.com/github/scientist)** (GitHub, Ruby; [Scientist.NET](https://github.com/scientistproject/Scientist.net) for .NET) runs the old and new code paths side by side **inside one process**. You wrap the call site in an experiment in code.

Where ShadowDiff differs, and what it costs:

- **Versus Scientist:** ShadowDiff works at the HTTP boundary between two separately deployed services, so neither service changes. That matters for the migration this was built for: .NET Framework to .NET 10, where the old and new code cannot be loaded into the same process. Scientist is the better tool when both paths live in one codebase and you want to compare a single method.
- **Versus Diffy:** ShadowDiff filters noise with explicit rules (ignored paths, order-insensitive arrays, tolerance) instead of running a second copy of the legacy service. That is cheaper and the report is easy to explain, but you have to know your noise fields. Diffy discovers them for you at the cost of a third deployment. ShadowDiff is also a .NET app on YARP, so a .NET team can read, extend and host it with the tools they already have, and the diff engine is a plain library (`ShadowDiff.Core`) usable without the proxy.
- ShadowDiff is a portfolio-sized MVP: in-memory storage, one proxy instance, a single read-only diagnostics dashboard. See [Limitations](#limitations).

## Safety

- **Idempotent methods only.** Only GET, HEAD and OPTIONS are ever shadowed. POST, PUT, PATCH, DELETE and everything else pass through untouched and are counted under `skippedNonIdempotent`. `ShadowedMethods` can narrow the set, but startup validation rejects any configuration that adds a non-idempotent method, so a config typo cannot make the proxy replay a payment against the rewrite.
- **Body caps.** Request and response bodies are captured up to `MaxBodyBytes` (default 1 MiB). An exchange with a larger request body is not shadowed (`skippedOversize`). When statuses are equal, an oversized response body on either side is not diffed (`skippedOversize`; the shadow's size is learned only after the replay), and non-JSON or content-encoded (for example gzip) responses are not diffed (`skippedNonJson`). A status mismatch is reported before any of these skips apply.
- **Header allow-list.** Only `Accept`, `Accept-Language`, `Content-Type` and `User-Agent` are forwarded to the shadow. `Authorization` and `Cookie` are never forwarded, so user credentials do not leave the primary path.
- **Isolation.** Shadow failures, timeouts and slow responses (including a stalled body, cut off by `ShadowTimeout`) do not reach the client: they show up in the worker's counters, and the client gets the legacy response either way. The worker shares the proxy process, so isolation covers shadow I/O, not shared resources such as memory, GC, CPU and the thread pool. In the Compose demo the proxy no longer waits for the rewrite to become healthy, so a rewrite that is down at cold start does not keep the proxy from starting (config change, not yet verified in a Docker run).
- **Redaction before retention.** A value at or below an `IgnoredPaths` or `RedactedPaths` pattern never appears in a diff example. The bounded example writer replaces it with `"[REDACTED]"` at any depth, so ignoring `$.user.email` still hides the email when the whole `$.user` object is reported as missing, extra, null or of a different type. `RedactedPaths` keeps the field in the comparison (drift is still reported) but hides its values. HTML encoding on the dashboard protects the page, not the data; redaction is what keeps the data out.
- **Examples off by default.** Literal example values are not retained at all unless `RetainExamples` is enabled: the store keeps paths, kinds and counts and nulls the payloads at retention time (keeping only a recognized budget name on the primary side of `ComparisonTruncated` markers, never user data), and the dashboard labels withheld payloads "(not retained)". Captured responses can contain other users' data, so keeping them is an explicit opt-in.
- **Diagnostics require authorization.** `GET /shadowdiff` and `GET /shadowdiff/stats` require HTTP Basic auth with the configured `DiagnosticsKey` as the password (any user name, constant-time comparison). With no key configured the routes fail closed and reject every request. Unmatched `/shadowdiff/*` paths stay inside the diagnostics group (401/404) instead of falling through to YARP. If a client attaches the diagnostics credential to an ordinary proxied request (a browser that answered the challenge may, per RFC 7617), the proxy strips that header before forwarding so the key never reaches the primary upstream, while unrelated upstream `Basic` credentials are forwarded untouched. The Docker Compose demo binds all ports to loopback and sets a demo key (`demo-diagnostics-key`); change it before using the demo anywhere shared.
- **Encoded output.** Every value on the dashboard comes from traffic and is HTML-encoded.

Note that "idempotent" is a property of the HTTP method by contract. If your legacy service has a GET that writes, the shadow replay will write too. There is no per-route exclusion yet (see [v2](#v2--cut-from-the-mvp)), so do not put ShadowDiff in front of such endpoints.

## Quickstart

### Docker Compose

```bash
docker compose up --build
./scripts/demo.sh                     # sends traffic, prints /shadowdiff/stats
open http://localhost:8080/shadowdiff # or xdg-open; the dashboard (Basic auth: any user name, password "demo-diagnostics-key")
```

All compose ports are bound to `127.0.0.1` only. The demo is a local tool and the diagnostics output can contain captured response data.

| Service | Port | Role |
|---|---|---|
| `proxy` | 8080 | ShadowDiff (YARP + tee + worker + stats) |
| `legacy` | 8081 | `demo/LegacyApi`, the primary |
| `rewrite` | 8082 | `demo/RewriteApi`, the shadow, with 3 deliberate bugs |

The proxy finds the upstreams through two environment variables, which is all you change to point it at real services:

```yaml
ReverseProxy__Clusters__legacy__Destinations__d1__Address: "http://legacy:8081/"
ShadowDiff__ShadowBaseUrl: "http://rewrite:8082/"
```

Each image is a multi-stage build (`mcr.microsoft.com/dotnet/sdk:10.0` to `mcr.microsoft.com/dotnet/aspnet:10.0`) running as the image's non-root `app` user. Compose waits for legacy to pass its `/health` check before starting the proxy; for rewrite it only waits until the container has started, since a slow or failing shadow must not keep the primary path down. (This Compose change is not yet verified in a Docker run.)

### Local `dotnet run`

Requires the .NET 10 SDK. From the repo root, in three terminals:

```bash
dotnet run --project demo/LegacyApi        # http://localhost:8081
dotnet run --project demo/RewriteApi       # http://localhost:8082
ShadowDiff__DiagnosticsKey=demo-diagnostics-key dotnet run --project src/ShadowDiff.Proxy  # http://localhost:8080
```

Then, in a fourth: `./scripts/demo.sh`. The defaults in `src/ShadowDiff.Proxy/appsettings.json` already point at `localhost:8081` and `localhost:8082`. The diagnostics key is required: without `ShadowDiff__DiagnosticsKey` the `/shadowdiff` routes reject every request (fail closed), and `demo.sh` sends the demo key by default (override with `DIAGNOSTICS_KEY`).

### Build and test

```bash
dotnet build ShadowDiff.sln
dotnet test ShadowDiff.sln
```

## Demo walkthrough

`demo/RewriteApi` is a copy of `demo/LegacyApi` with exactly 3 bugs, each marked `// DELIBERATE BUG n` in `demo/RewriteApi/Program.cs`. Both services also return a fresh `meta.timestamp` and `meta.requestId` on every call, which is noise.

| Bug | Endpoint | What the rewrite does | What ShadowDiff reports |
|---|---|---|---|
| 1 | `GET /orders/{id}` | Rounds the total to a whole number | `$.total` `ValueMismatch`, `42.75` vs `43` |
| 2 | `GET /orders/{id}` | Returns `couponCode: ""` instead of `null` | `$.couponCode` `NullMismatch`, `null` vs `""` |
| 3 | `GET /users` | Returns the users in reverse order | `ValueMismatch` on each field of each moved element |
| noise | both | Fresh `meta.timestamp` / `meta.requestId` | nothing (ignored by the default rules) |

Verified output: the real `LegacyApi` and `RewriteApi` payloads, compared by the real `JsonDiffEngine` with the demo's ignore rules, give

- `GET /orders/1`: exactly 2 diffs, `$.total` `ValueMismatch` (`42.75` vs `43`) and `$.couponCode` `NullMismatch` (`null` vs `""`). The `meta` differences are ignored.
- `GET /users`: 12 diffs. There are 5 users with 3 fields each; reversing moves 4 of them (the middle user stays at index 2), so 4 × 3 = 12 `ValueMismatch` entries from `$[0].id` to `$[4].email`.

Bug 3 shows a design decision. Order drift is real drift for a client that renders a list as-is, so arrays are ordered by default. If order does not matter for an endpoint, declare it. `/users` returns a bare array, so its path is `$`:

```json
"ShadowDiff": { "OrderInsensitiveArrayPaths": [ "$" ] }
```

With that rule the 12 `/users` diffs disappear and the two `/orders` bugs remain. (Rules apply to every endpoint; per-route rules are on the v2 list.)

`scripts/demo.sh` also sends one `POST /orders`. Legacy has no such route and answers 404; the point is that the POST appears under `skippedNonIdempotent` and is never sent to the rewrite.

The stats JSON has this shape (values are whatever your run produced; with default `RetainExamples: false`, example values are `null`, or populated when `RetainExamples: true`):

```json
{
  "generatedAt": "...",
  "counters": {
    "shadowJobsEnqueued": 0, "dropped": 0, "skippedNonIdempotent": 0, "skippedOversize": 0,
    "skippedNonJson": 0, "completed": 0, "truncated": 0, "failed": 0, "totalDiffs": 0
  },
  "queue": { "depth": 0, "capacity": 100 },
  "rejectedRecords": 0,
  "endpoints": [
    {
      "endpoint": "GET /orders/{id}", "compared": 0, "withDiffs": 0, "totalDiffs": 0,
      "diffs": [
        { "path": "$.total", "kind": "ValueMismatch", "count": 0, "firstSeen": "...", "lastSeen": "...",
          "examplePrimary": null, "exampleShadow": null }
      ]
    }
  ],
  "examplesRetained": false
}
```

## Performance

This README quotes no latency or throughput numbers. They depend on the machine, the OS, the network and the upstreams, and a number measured on one laptop says little about your setup.

What the design guarantees is structural: the request path does no shadow I/O and never awaits shadow work. Its residual costs are:

- **One in-memory copy of each body.** The request body is copied as YARP reads it for forwarding, and the response body as it is written to the client. Each copy is capped at `MaxBodyBytes` and grows with the bytes actually seen (starting at 16 KiB or less), so a small body never costs a cap-sized allocation. A body past the cap releases its copy and keeps streaming.
- **Bounded queued memory.** Each queued job holds at most one request body and one response body, so the bodies waiting in the queue are bounded by `QueueCapacity` × (2 × `MaxBodyBytes`).
- **No disk spooling and no pre-read latency.** The request body is never read ahead of forwarding, never buffered to disk, and never rewound.
- **One non-blocking `TryEnqueue`** per shadowed exchange, after building the job (header copy and the two captured bodies).
- **Shared process.** The worker runs in the proxy process, so its diffing, allocations and GC pressure compete with the request path for the same CPU, memory and thread pool.

Under overload the proxy sheds shadow jobs (`dropped`) instead of waiting for queue capacity. The capture costs above are paid before a job is admitted or dropped.

Measure it yourself:

```bash
./scripts/load.sh                    # N sequential GETs direct to legacy vs through the proxy (avg, p50, p95, max)
N=1000 REQ_PATH=/users ./scripts/load.sh
```

For concurrent load, point [hey](https://github.com/rakyll/hey) or [k6](https://k6.io/) at `http://localhost:8081/orders/1` (direct) and `http://localhost:8080/orders/1` (proxy) and compare; the header of `scripts/load.sh` has example commands. Then look at `dropped` in `/shadowdiff/stats` to see how much shadow work was shed.

## Configuration

Section `ShadowDiff` in `src/ShadowDiff.Proxy/appsettings.json`; every key can be overridden by environment variable (`ShadowDiff__<Key>`, list items as `ShadowDiff__IgnoredPaths__0`). Validated at startup; invalid configuration stops the app.

| Key | Default | Notes |
|---|---|---|
| `ShadowBaseUrl` | `http://localhost:8082/` | Absolute http(s) URL of the rewrite |
| `QueueCapacity` | `100` | 1 to 100,000 |
| `MaxBodyBytes` | `1048576` | Per side; 1 B to 64 MiB |
| `ShadowTimeout` | `00:00:10` | One deadline per shadow exchange: send, response headers and the full body read; at most 5 min |
| `ShadowedMethods` | `GET, HEAD, OPTIONS` | Must be a subset of those three |
| `IgnoredPaths` | `$.meta.timestamp`, `$.meta.requestId` | Exact, subtree, `[*]` and `.*` patterns |
| `OrderInsensitiveArrayPaths` | none | Same pattern syntax |
| `RedactedPaths` | none | Same pattern syntax; compared, but values shown as `"[REDACTED]"` in examples |
| `NumericTolerance` | `0` | Absolute, a non-negative `decimal`; `0` means exact for any JSON number |
| `MaxDiffsPerComparison` | `1000` | Per-comparison budget; at least 1 |
| `MaxComparisonOutputBytes` | `1048576` | Per-comparison budget for path and example text; at least 1 |
| `MaxComparisonSteps` | `2000000` | Per-comparison budget for visited nodes; at least 1 |
| `RetainExamples` | `false` | Keep literal example values in the store/diagnostics; off means payloads are nulled at retention |
| `DiagnosticsKey` | none | Basic-auth password for `/shadowdiff` and `/shadowdiff/stats`; unset or empty means those routes reject every request, and whitespace-only values are rejected at startup |

The primary upstream is standard YARP configuration (`ReverseProxy` section; the demo uses cluster `legacy`, destination `d1`).

## Documentation

The [docs/](docs/README.md) directory goes deeper than this README:

- [Architecture](docs/architecture.md): components, request and background data flow, the worker outcome precedence, and the main algorithms.
- [Design decisions](docs/decisions.md): what was chosen, why, what was rejected, and the trade-offs.
- [Limitations](docs/limitations.md): honest limits, scaling bounds, security scope, what this is not, and what could not be verified.
- [Interview guide](docs/interview-guide.md): likely questions with short answers grounded in this code.

## Tests

| Project | Tests | Covers |
|---|---|---|
| `tests/ShadowDiff.Core.Tests` | 369 | Every diff kind, nested object and array paths, ignore rules (exact, subtree, wildcard), ordered and order-insensitive arrays with duplicates, tolerance boundaries, `1` vs `1.0`, null handling, root scalars, special-character keys, path parsing, duplicate keys, depth limit (capped at 1,024), comparison budgets (including lazy step-charged raw-form tie-breaks and the 256 leftover-pairing cap) and truncated outcomes, recursive redaction of examples (including paired order-insensitive elements and array lengths), immutable rule and diff collections |
| `tests/ShadowDiff.Proxy.Tests` | 354 | Queue shedding and exact drop accounting under concurrency, non-idempotent skip, tee capture (sync/async, `RequestAborted`, error isolation) and header policy, oversize and non-JSON skips (including shadow `Content-Type` and `identity` encoding), deterministic timeout, capture-to-replay escaped path preservation, oversize, and constructor-compatibility client tests, worker with a fake shadow client (diffs, invalid JSON, throwing store, failures, survival, shutdown), store aggregation, concurrent snapshot safety and caps, truncation marker over the cap and allowlisted reason retention when examples are off, diagnostics authorization (SHA-256 constant-time compare unit tests + loopback Basic auth), diagnostics credential stripped from single- and multi-value `Authorization` headers on proxied and unmatched `/shadowdiff/*` traffic, path normalization, options validation (including whitespace diagnostics key rejection) and URL hygiene, constructor guards, DI handler settings, dashboard encoding (hostile paths and examples, static-only scripts), every diff kind's label and enum, truncation and storage-limit states, queue thresholds, large counters, long-example disclosures, render caps with omission notices for very large snapshots, brand shell, Bengali dictionary coverage, the no-JavaScript fallback, and the dashboard script (refresh, pause, retry, backoff, focus and selection handling, theme and language) run in Node by `DashboardScriptHarness.js` |
| `tests/ShadowDiff.Acceptance.Tests` | 6 | In-process acceptance: the real `LegacyApi`, `RewriteApi` and `ShadowDiff.Proxy` programs hosted via `WebApplicationFactory`/TestServer with in-memory transports (not a Docker run; no sockets, no fixed ports). Legacy response returned byte-for-byte, exact `/orders/1` (including wire string-enum JSON) and `/users` findings, a shadow that stalls its body after the headers (timed out, worker keeps going), the shadow down, and diagnostics route matching without trailing slash or proxy fallthrough |

729 xUnit test cases (counted by discovered test cases across `[Fact]` and expanded `[Theory]` rows: 369 Core + 354 Proxy + 6 Acceptance). Sixteen `DiagnosticsAuthTests` cases bind a real loopback Kestrel port. Thirty-six dashboard script cases (35 harness scenarios plus the scenario-list check) start an external `node` process; they are skipped only when the `node` executable cannot be found, except under CI (`CI` set), where they fail instead. A `node` that is found but times out, exits nonzero or cannot be started fails them with its diagnostics. The remaining 677 run in-process without sockets or child processes. CI (`.github/workflows/ci.yml`) runs restore, `dotnet format --verify-no-changes`, build, and test with XPlat Code Coverage on every push and pull request, then validates the compose file and builds the images. No coverage percentage is quoted here: the test projects reference `coverlet.collector` and CI uploads the Cobertura reports, but no figure from a run is recorded in this repository.

## Limitations

Known and deliberate for an MVP:

- **In-memory store.** Stats are lost on restart and are per proxy instance. Running several proxy replicas gives several partial reports.
- **Shadow runs after the primary.** The replay happens some milliseconds later, so data that changed in between (a stock count, a balance) shows up as drift. Fields like that belong in `IgnoredPaths`.
- **Writes are not compared.** Only idempotent methods are shadowed, so bugs that only appear on POST/PUT paths are out of scope.
- **Shedding is load-dependent.** Under heavy traffic a growing share of requests is dropped instead of compared, and there is no sampling rate to make that share predictable. `dropped` tells you how much.
- **Encoded and large responses are skipped.** If legacy compresses responses (YARP forwards the client's `Accept-Encoding`), those exchanges are counted as `skippedNonJson` and not diffed.
- **Credentials are not forwarded.** Endpoints on the rewrite that require `Authorization` or cookies will fail or differ; they need a service credential or a shadow environment without auth.
- **Endpoint grouping is heuristic.** Integer and GUID path segments become `{id}`; other ids (slugs, composite keys) create one entry per value, bounded by the store's 1,000-endpoint cap.
- **Global rules.** Ignore, ordering and tolerance rules apply to every endpoint.
- **In-process acceptance tests only.** The automated acceptance suite (`tests/ShadowDiff.Acceptance.Tests`) runs the real demo programs and proxy on `TestServer` over in-memory transports rather than live containers; CI validates `docker compose config` and builds the images, while running `docker compose up` plus `./scripts/demo.sh` is manual.
- **Docker not run end to end.** In the environment this was written in, the Docker CLI and Compose plugin exist and `docker compose config --quiet` succeeds, but no Docker daemon was reachable. The images, the health checks, the `service_started` dependency on `rewrite` and the `docker compose up` demo flow have therefore never been executed here. The `dotnet run` path and the in-process acceptance tests are the verified ones.

## v2 / cut from the MVP

- Persistent storage (SQLite via EF Core) behind the existing `IDiffStore` interface, with history and trends per endpoint.
- OpenTelemetry metrics and traces instead of the counters in `/shadowdiff/stats`.
- Sampling rate (shadow N % of traffic) and per-route opt-in/opt-out.
- Per-route diff rules, and endpoint templates taken from YARP route metadata instead of path heuristics.
- Optional replay of non-idempotent requests against a disposable sandbox environment.
- Diffy-style automatic noise detection using a second legacy instance.
- Decompression of gzip/brotli responses before diffing.
- Header and status-code diffing beyond the status mismatch at `$`.

## Tech stack

- .NET 10, C# (latest), nullable enabled, warnings as errors, `latest-recommended` analyzers, `.editorconfig` with `dotnet format` verification in CI
- ASP.NET Core minimal APIs, [YARP](https://github.com/microsoft/reverse-proxy) 2.3 (`Yarp.ReverseProxy`)
- `System.Threading.Channels` (bounded channel), `BackgroundService`, `IHttpClientFactory`, `TimeProvider`
- `System.Text.Json` (`JsonDocument` / `JsonNode`) for the diff engine
- xUnit, `Microsoft.Extensions.TimeProvider.Testing`
- Docker (multi-stage, non-root), Docker Compose, GitHub Actions

## Repository layout

```
src/ShadowDiff.Core/      diff engine, rules, JSON paths (no ASP.NET dependency)
src/ShadowDiff.Proxy/     YARP proxy, tee middleware, queue, worker, store, stats, dashboard
demo/LegacyApi/           primary demo service (port 8081)
demo/RewriteApi/          shadow demo service with 3 deliberate bugs (port 8082)
tests/                    xUnit tests for Core and Proxy, plus the in-process acceptance suite
scripts/demo.sh           demo traffic + stats
scripts/load.sh           measure direct vs proxied latency on your machine
docker-compose.yml        proxy + legacy + rewrite
```
