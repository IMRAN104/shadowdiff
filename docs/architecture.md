# Architecture

ShadowDiff is split into two production assemblies plus two standalone demo services:

- `ShadowDiff.Core`: pure .NET 10 library with no ASP.NET or YARP dependency. Provides semantic JSON diffing (`JsonDiffEngine`), exact numeric comparison (`JsonNumber`), path formatting and pattern matching (`JsonPath`, `PathPattern`), rule validation (`DiffRules`), and bounded comparison results (`JsonComparisonResult`).
- `ShadowDiff.Proxy`: ASP.NET Core minimal API host built on YARP 2.3.0 (`Yarp.ReverseProxy`). Handles reverse proxying, request/response teeing, bounded queueing, background shadow replay, diff aggregation, and authenticated diagnostics.

## Component map

| Layer | Key types | Responsibility |
|---|---|---|
| Startup & DI | `Program`, `ShadowDiffServiceCollectionExtensions`, `ShadowDiffOptions`, `ShadowDiffOptionsValidator` | Binds `ShadowDiff` config once at startup (`ValidateOnStart`), registers YARP and the named `shadow` `HttpClient`, maps `/shadowdiff` diagnostics routes and the YARP pipeline. |
| Capture (hot path) | `ShadowTeeMiddleware`, `CapturingReadStream`, `CapturingStream`, `CappedBodyBuffer`, `ShadowHeaders`, `ResponseComparability` | Strips diagnostics credentials before forwarding, wraps streams for shadowed methods without pre-reading, captures up to `MaxBodyBytes` per side, builds `ShadowJob`, and calls non-blocking `TryEnqueue`. |
| Queue & metrics | `ShadowQueue`, `ShadowJob`, `PrimaryBodyState`, `ShadowMetrics` | Bounded MPSC handoff (`Channel.CreateBounded<ShadowJob>`, `DropWrite`, single reader) and lock-free `Interlocked` counters. |
| Shadow replay | `ShadowWorker`, `IShadowClient`, `HttpShadowClient` | Single-consumer `BackgroundService` that replays jobs under one linked `ShadowTimeout` deadline, evaluates comparison precedence, and records results. |
| Diff engine | `JsonDiffEngine`, `JsonValues`, `JsonNumber`, `DiffRules`, `PathPattern`, `PathParser`, `JsonPath` | Stateless, thread-safe structural JSON comparison with ignore/redaction/unordered rules, arbitrary-magnitude numeric tolerance, and three per-comparison budgets. |
| Storage & UI | `IDiffStore`, `InMemoryDiffStore`, `EndpointNormalizer`, `ShadowDiffStats`, `DashboardRenderer`, `DiagnosticsAuthorization` | Normalizes integer/GUID path segments to `{id}`, aggregates diffs per `(endpoint, path, kind)` under soft caps, strips examples unless `RetainExamples` is enabled, and serves Basic-auth JSON and HTML diagnostics. |

## Data flow

```mermaid
flowchart LR
    C[Client] --> R{Route match}
    R -->|/shadowdiff/*| AUTH[DiagnosticsAuthorization filter]
    AUTH -->|401 Unauthorized| C
    AUTH -->|200 OK / 404| DIAG[Stats JSON or HTML dashboard]

    R -->|YARP catch-all| TEE[ShadowTeeMiddleware]
    TEE --> YARP[SessionAffinity / LoadBalancing / PassiveHealthChecks / Forwarder]
    YARP --> LEG[Legacy upstream]
    LEG -->|Primary response streamed through| C

    TEE -.->|TryEnqueue, synchronous| Q[(ShadowQueue<br/>bounded DropWrite)]
    Q --> W[ShadowWorker<br/>single BackgroundService]
    W --> SC[HttpShadowClient<br/>linked ShadowTimeout]
    SC --> REW[Rewrite upstream]
    W --> DIFF[JsonDiffEngine]
    DIFF --> STORE[(InMemoryDiffStore)]
    STORE --> DIAG
```

### Hot path (`ShadowTeeMiddleware`)

`ShadowTeeMiddleware` is registered at the front of YARP's proxy pipeline in `Program.cs` (followed by `UseSessionAffinity`, `UseLoadBalancing`, and `UsePassiveHealthChecks`). Because it runs inside `MapReverseProxy`, `/shadowdiff` requests never enter it unless a custom host invokes it directly.

For every request entering the tee:

1. **Credential hygiene:** If `DiagnosticsAuthorization.ContainsCredential` detects the configured `DiagnosticsKey` in any `Authorization` header value (single-value, multi-value, or comma-joined), the entire `Authorization` header is removed before forwarding so a browser's cached Basic credential for the dashboard cannot leak to the primary upstream. Unrelated `Basic` or `Bearer` credentials pass through untouched.
2. **Diagnostics prefix guard:** Paths starting with `/shadowdiff` pass through without capture or metric increments.
3. **Method gate:** Only methods in `EffectiveShadowedMethods` (validated to be a subset of `GET`, `HEAD`, `OPTIONS`) are shadowed. Everything else increments `skippedNonIdempotent` and runs downstream with unwrapped streams.
4. **Upfront request size gate:** If `request.ContentLength > MaxBodyBytes`, the middleware increments `skippedOversize` and runs downstream unwrapped.
5. **Pass-through stream wrapping:**
   - `request.Body` is wrapped in `CapturingReadStream` only when `MayHaveBody` is true (non-zero `ContentLength`, or `IHttpRequestBodyDetectionFeature.CanHaveBody`, or a `Transfer-Encoding` header). Reads pass straight through as YARP pulls them; each read is clamped to 64 KiB (`MaxReadBytes`).
   - `response.Body` is wrapped in `CapturingStream`. Every write goes to the client stream first, then copies into `CappedBodyBuffer`. On the first non-empty write, `SafeShouldCapture` checks `ResponseComparability.IsComparableJson` (`Content-Encoding` empty or `identity`, and `Content-Type` equal to `application/json` or `application/*+json`). Any exception inside `SafeShouldCapture` is logged at Warning and treated as non-JSON so the primary write cannot fail.
   - `finally` always restores the original request and response streams before returning or propagating downstream exceptions.
6. **Job admission:**
   - If the request capture overflowed mid-stream: increment `skippedOversize`, enqueue nothing.
   - If the request capture did not finish (`!Completed`, meaning EOF was not reached or `BytesRead != ContentLength`): enqueue nothing (not counted).
   - If `context.RequestAborted` is cancelled: enqueue nothing (not counted).
   - Otherwise, build a `ShadowJob` with `PrimaryBodyState` (`Comparable`, `NotJson`, or `TooLarge`), allow-listed headers (`ShadowHeaders.Capture`, omitting any header named in `Connection` per RFC 9110 section 7.6.1), and optional `EscapedPath` (see below). Even `NotJson` and `TooLarge` primary responses produce a status-only job with an empty `PrimaryBody` so status mismatches are still detected.
   - Call `ShadowQueue.TryEnqueue(job)`. Any exception in the post-forward job-building step is caught, logged at Warning, and swallowed because the primary response has already been sent.

### Background path (`ShadowWorker` and `HttpShadowClient`)

`ShadowWorker` is a single-consumer `BackgroundService` reading `_queue.Reader.ReadAllAsync(stoppingToken)`. Running one job at a time keeps shadow concurrency fixed at 1 while `ShadowQueue` sheds excess load.

For each job, `HttpShadowClient.SendAsync`:

1. Arms a `CancellationTokenSource(_timeout, _time)` linked with the worker's `stoppingToken`. The named `shadow` `HttpClient` sets `Timeout = Timeout.InfiniteTimeSpan` so this linked token is the only timer (avoiding races with `HttpClient.Timeout`).
2. Builds the target URI by concatenating `ShadowBaseUrl` (trimmed of trailing `/`) + `EncodeReplayPath(job)` + `job.QueryString`, preserving any base path configured on `ShadowBaseUrl`.
3. Sends via `SocketsHttpHandler` configured with `AllowAutoRedirect = false`, `UseCookies = false`, `AutomaticDecompression = DecompressionMethods.None`, and `PooledConnectionLifetime = 2 minutes`, using `HttpCompletionOption.ResponseHeadersRead`.
4. Skips the advertised `Content-Length > MaxBodyBytes` shortcut for `HEAD`, `204 No Content`, and `304 Not Modified` (which transfer no body). For other responses over the cap, returns `BodyTooLarge = true` without reading the stream.
5. Reads the body incrementally with `ReadCappedAsync` (`CappedBodyBuffer`, 16 KiB read chunk). If the linked deadline expires (even if the underlying stream raises `IOException`), `SendAsync` throws `TimeoutException`. If `stoppingToken` fires, it re-ties and propagates `OperationCanceledException`. If a non-cancellation read error occurs mid-body after headers arrived, `HttpShadowClient` logs Warning (method, path, status, exception; never the query string) and returns `ShadowResponse` with `BodyReadFailed = true` and the received status code.

### Worker outcome state machine (`ShadowWorker.Compare`)

Once `HttpShadowClient.SendAsync` returns a `ShadowResponse` (transport errors and timeouts go directly to `failed`), the worker evaluates outcomes in strict precedence order:

```mermaid
flowchart TD
    S[ShadowResponse received] --> P1{PrimaryStatusCode != StatusCode?}
    P1 -->|yes| D1[Record single ValueMismatch at $<br/>HTTP primary vs HTTP shadow] --> C1[Count completed]
    P1 -->|no| P2{shadow.BodyReadFailed?}
    P2 -->|yes| P2A{PrimaryBodyState is NotJson or TooLarge?}
    P2A -->|yes| SK1[Count skippedNonJson or skippedOversize]
    P2A -->|no| F1[Count failed]
    P2 -->|no| P3{PrimaryBodyState is NotJson or TooLarge?}
    P3 -->|yes| SK2[Count skippedNonJson or skippedOversize]
    P3 -->|no| P4{shadow.BodyTooLarge?}
    P4 -->|yes| SK3[Count skippedOversize]
    P4 -->|no| P5{Both bodies empty?}
    P5 -->|yes| D2[Record 0 diffs] --> C2[Count completed]
    P5 -->|no| P6{Shadow is comparable JSON?}
    P6 -->|no| SK4[Count skippedNonJson]
    P6 -->|yes| P7[JsonDiffEngine.CompareJson]
    P7 --> P8{result.Compared?}
    P8 -->|no| SK5[Count skippedNonJson + Debug log]
    P8 -->|yes| REC[store.Record diffs] --> P9{result.IsTruncated?}
    P9 -->|yes| T1[Count truncated + real diff count]
    P9 -->|no| C3[Count completed + real diff count]
```

`store.Record` always executes before incrementing `completed` or `truncated`. If a custom `IDiffStore` throws, `ProcessAsync` catches it, logs Error (path only, never query), and increments `failed` once without double-counting.

## Key algorithms

### Capped incremental buffering (`CappedBodyBuffer`)

Used by `CapturingReadStream`, `CapturingStream`, and `HttpShadowClient.ReadCappedAsync`:

- Allocates lazily on the first non-empty write, starting at `min(limit, 16 KiB)`.
- Doubles capacity up to `limit`, never exceeding `limit`.
- If a write would push total bytes past `limit`, sets `Overflowed = true`, clears the buffer reference so the backing array can be collected immediately, and rejects further appends while streaming continues to the client or upstream.

### Exact drop accounting in `DropWrite` mode (`ShadowQueue`)

In .NET's `BoundedChannelFullMode.DropWrite`, `ChannelWriter.TryWrite` returns `true` even when it drops the new item. `ShadowQueue` attaches an `OnItemDropped` callback that runs synchronously inside `TryWrite`:

1. `TryEnqueue` clears `[ThreadStatic] t_lastDropped` and calls `_channel.Writer.TryWrite(job)`.
2. If `TryWrite` returns `false`, the channel was completed (`Complete()`), so `TryEnqueue` returns `false` without incrementing `dropped`.
3. If the channel was full, `OnItemDropped` runs synchronously on the calling thread, stores `t_lastDropped = job`, and increments `dropped`.
4. `TryEnqueue` checks `ReferenceEquals(t_lastDropped, job)` to return `false`; otherwise it increments `shadowJobsEnqueued` and returns `true`.

`AllowSynchronousContinuations = false` ensures a writer on the request thread never runs worker continuations inline.

### Escaped path capture and replay (`ShadowTeeMiddleware` and `HttpShadowClient`)

ASP.NET Core decodes `HttpRequest.Path`, which loses the distinction between literal `%2F` and `/` or `%2523` and `%23`. To replay the exact target resource without corrupting diagnostics:

1. `ShadowTeeMiddleware.CaptureEscapedPath` reads `IHttpRequestFeature.RawTarget`, strips any query/fragment (and scheme/authority for absolute-form targets), and strips `Request.PathBase` segment by segment on decoded boundaries (handling trailing slashes on `PathBase`).
2. It unescapes the remaining raw path while preserving `%2F`/`%2f` triplets (`UnescapePreservingEncodedSlashes`) and checks exact ordinal agreement with `Request.Path`. If earlier middleware rewrote `Path` or broke segment boundaries, `EscapedPath` is discarded (`null`).
3. `HttpShadowClient.EncodeReplayPath` uses `EscapedPath` via `new PathString(escaped).ToUriComponent()` when present; otherwise it escapes literal `%` to `%25` in decoded `job.Path` before `ToUriComponent()`. Diagnostics and logs always use decoded `job.Path`.

### Exact arbitrary-magnitude JSON numbers (`JsonNumber`)

`JsonNumber` parses JSON number token text directly into `(sign, trimmedDigits, BigInteger exponent)` where `value = sign * int(trimmedDigits) * 10^exponent`:

- Exact equality (`NumericTolerance == 0`) compares sign, exponent, and trimmed digit string. `1`, `1.0`, `1e0`, and `10e-1` normalize identically; `1e400` and `2e400` stay distinct; `1e-400` is non-zero.
- Tolerance checks (`|a - b| <= tolerance`, where `tolerance` is a non-negative `decimal`) reduce to `CompareSumMinusNumber(y, t, x)` for non-negative `y, t, x`. Each operand covers one digit-position interval `[exp, exp + digits)`. Sorting the at most 6 interval endpoints partitions the axis into covered segments and empty gaps. A bottom-up pass computes carries over covered positions only (gaps break carry chains in O(1)), and a top-down pass finds the first differing digit. Total time and space are linear in the input significand digit counts, independent of exponent magnitude.

### Order-insensitive array comparison (`JsonDiffEngine.Walker`)

For any array whose path matches `OrderInsensitiveArrayPaths`:

1. **Canonicalization:** Each element is serialized by `WriteCanonical` (sorted object keys, canonical numbers, `~` for ignored paths, sorted elements for nested order-insensitive arrays), charging `MaxTraversalSteps`.
2. **Deterministic tie-breaking:** When two elements share a canonical key (for example `1` and `1.0`, or elements differing only in ignored subtrees), `ComputeRawForTies` computes `RawForm` lazily only for tied groups. `JsonValues.RawForm` uses an iterative explicit stack, visits children incrementally, charges every step to `MaxTraversalSteps`, handles lone surrogates safely, and degrades individual unserializable nodes to `?`.
3. **Maximum matching (`MatchUnordered`):**
   - Seeds exact canonical matches in `(canonical, raw, index)` order. When `NumericTolerance == 0`, canonical equality equals equivalence, so seeding is already maximum in linear time.
   - When `NumericTolerance > 0` and unmatched elements remain with free shadow elements, runs iterative DFS Kuhn augmenting-path matching over roots and candidates sorted in `(canonical, raw, index)` order, charging every candidate inspection to `MaxTraversalSteps`.
4. **Leftover pairing (`PairLeftovers`):**
   - Unmatched primary and shadow elements are ordered by `(canonical, raw, index)`.
   - If `primaryLeftovers.Count * shadowLeftovers.Count <= 256`, each primary leftover runs `SpeculativeDiffCount` against each remaining shadow leftover and picks the one with fewest diffs (ties prefer a pair containing a `TypeMismatch` or `NullMismatch`, then canonical order). Speculation restores `_diffs`, path stacks, and `_outputBytes` after each trial, while keeping traversal steps charged.
   - Above 256 pairs, speculation is skipped up front and leftovers pair directly in canonical order.
   - Paired leftovers are compared structurally via `PushPair(primaryIndex, shadowIndex)` so diffs report at the primary index while shadow example redaction checks the shadow element's actual index. Unpaired leftovers are reported as `MissingInShadow` or `ExtraInShadow`.

### Per-comparison budgets and recursive redaction (`Walker`)

- `MaxDiffs` (default 1,000), `MaxOutputBytes` (default 1 MiB UTF-16 bytes = `2 * (pathLen + primaryLen + shadowLen)`), and `MaxTraversalSteps` (default 2,000,000) bound every comparison.
- `_pathLength` is maintained incrementally on `Push`/`Pop` via `JsonPath.FormattedLength`, so a diff whose path alone exceeds `MaxOutputBytes` triggers `BudgetExceededException` before the path string is allocated.
- Exceeding any budget unwinds to `Walker.Run`, which appends one uncharged `ComparisonTruncated` sentinel at `$` with the `ComparisonTruncationReason` name as `PrimaryValue` (so truncated results hold at most `MaxDiffs + 1` entries).
- `Format` / `WriteDisplay` serializes examples directly into a bounded `StringBuilder`, stopping past `MaxValueLength` (default 256 chars, truncated with `…` without splitting UTF-16 surrogate pairs) and checking `rules.IsHidden(activePath)` (`RedactedPaths` or `IgnoredPaths`) at every node depth, replacing hidden subtrees with `"[REDACTED]"` before any example string is returned.
