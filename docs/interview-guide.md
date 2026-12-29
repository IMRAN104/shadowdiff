# Interview Guide

Concise technical questions an interviewer is likely to ask about ShadowDiff, with answers grounded in the current code, expected follow-ups, and honest caveats.

## 1. Why build ShadowDiff as a YARP reverse proxy instead of using Scientist.NET inside the application?

**Answer:** ShadowDiff targets migrations across runtime boundaries, such as .NET Framework to .NET 10, where legacy and rewritten code cannot live in the same process. Running at the HTTP boundary on YARP (`Program.cs`, `ShadowTeeMiddleware`) requires zero code changes in either service and exercises real HTTP routing, status codes, and JSON serialization. Scientist.NET is a better fit when both code paths live inside one process and you want to test a single internal method.

**Follow-up: What does the proxy boundary cost you?**
One extra network hop on live traffic, no visibility into internal method-level state or database queries, and inability to compare endpoints whose responses depend on per-user credentials that are not forwarded to the shadow.

## 2. How do you guarantee that a slow or dead shadow service does not degrade the primary path?

**Answer:** Three structural boundaries keep shadow I/O off the request thread:
1. `ShadowTeeMiddleware` wraps streams in pass-through wrappers (`CapturingReadStream`, `CapturingStream`) and hands the completed `ShadowJob` to `ShadowQueue.TryEnqueue`, which is synchronous and never awaits shadow work.
2. `ShadowQueue` wraps `Channel.CreateBounded<ShadowJob>` with `BoundedChannelFullMode.DropWrite` and `AllowSynchronousContinuations = false`. When the queue is full, the newest job is shed immediately instead of blocking producers.
3. `ShadowWorker` is a single `BackgroundService` consumer, and `HttpShadowClient` enforces one linked `CancellationTokenSource(ShadowTimeout, TimeProvider)` covering request send, response headers, and every body read (with `HttpClient.Timeout = Timeout.InfiniteTimeSpan` so no second timer races it). Exceptions are caught per job and counted under `failed`.

**Honest limitation:** Isolation covers shadow I/O, not host resources. The request path still copies request and response bytes up to `MaxBodyBytes` per side, and the worker shares the same process CPU, GC heap, and thread pool as YARP.

## 3. How does `ShadowQueue` count drops accurately in `DropWrite` mode?

**Answer:** In .NET's `BoundedChannelFullMode.DropWrite`, `ChannelWriter.TryWrite` returns `true` even when it drops the item. `ShadowQueue` registers an `OnItemDropped` callback on `Channel.CreateBounded`, which the runtime invokes synchronously on the caller's thread inside `TryWrite`. `OnItemDropped` increments `ShadowMetrics.Dropped()` and stores the dropped job in a `[ThreadStatic]` field (`t_lastDropped`). `TryEnqueue` checks `ReferenceEquals(t_lastDropped, job)` to return `false` without double-counting, while a `false` from `TryWrite` itself indicates a completed channel (`Complete()`) and does not count as a drop. This is verified under concurrency by `ShadowQueueTests` (8 writers x 5,000 writes against a full queue).

## 4. Why did you write custom `CapturingReadStream` and `CapturingStream` instead of calling `EnableBuffering()`?

**Answer:** `EnableBuffering()` reads ahead before forwarding and can spool bodies to temporary files on disk. `CapturingReadStream` copies bytes lazily as YARP reads them for forwarding (clamping each read to 64 KiB via `MaxReadBytes`), never requires seekability, and never touches disk. Both wrappers share `CappedBodyBuffer`, which starts at `min(MaxBodyBytes, 16 KiB)`, doubles up to `MaxBodyBytes`, and drops its backing array immediately on overflow so streaming to the client or upstream continues uninterrupted.

**Follow-up: What happens if YARP stops reading the request body early?**
`CapturingReadStream.Completed` requires `BytesRead == declaredLength` when `Content-Length` is known, or EOF otherwise. An incomplete read or an aborted request (`context.RequestAborted`) emits no shadow job so we never replay a truncated request body.

## 5. Why not skip non-JSON or oversized primary responses in the tee middleware?

**Answer:** Because a status-code regression (for example legacy returning an HTML 500 while rewrite returns a JSON 200, or legacy JSON 200 vs rewrite oversized 500) is one of the highest-signal migration bugs. `ShadowTeeMiddleware` still enqueues a status-only `ShadowJob` (`PrimaryBodyState.NotJson` or `TooLarge`, empty `PrimaryBody`). In `ShadowWorker.Compare`, status codes are compared first and recorded as a single `ValueMismatch` at `$` (`HTTP X` vs `HTTP Y`). Body skips (`skippedNonJson`, `skippedOversize`) and mid-body shadow read failures (`BodyReadFailed`) only apply when status codes match.

**Trade-off:** Non-JSON and oversized primary requests still consume one shadow HTTP round trip to read the shadow status code.

## 6. How does semantic JSON number comparison avoid floating-point bugs and exponent DoS?

**Answer:** `JsonNumber` (`src/ShadowDiff.Core/Diffing/JsonValues.cs`) parses raw JSON number token text directly into `(sign, trimmedDigits, BigInteger exponent)`.
- At tolerance 0, equality compares sign, trimmed digits, and `BigInteger` exponent directly, so `1 == 1.0 == 1e0`, `9007199254740992 != 9007199254740993`, `1e400 != 2e400`, and `1e-400 != 0`.
- With a non-negative `decimal` tolerance, `IsWithin` reduces `|a - b| <= tol` to `CompareSumMinusNumber(y, t, x)` on three non-negative operands. Each operand spans one interval `[exp, exp + digits)`. Sorting the at most 6 endpoints splits the axis into covered segments and empty gaps. A bottom-up carry pass walks only covered positions (gaps break carries in O(1)), and a top-down pass decides the sign in O(total significand digits) time and space, never scaling by `10^exp`.

**Follow-up: What is the limit on `NumericTolerance` itself?**
`NumericTolerance` is a `decimal`, so the tolerance value itself is bounded by `decimal.MaxValue` (~7.92e28) and 28 to 29 significant digits, even though the compared JSON numbers can be arbitrarily large or small.

## 7. How does order-insensitive array matching work, and how do you keep it deterministic and DoS-safe?

**Answer:** Arrays are ordered by default because reordering can break UIs. For paths matching `OrderInsensitiveArrayPaths`:
1. Each element is canonicalized (`WriteCanonical`: sorted object keys, canonical numbers, `~` for ignored paths, sorted nested unordered arrays).
2. Exact canonical matches are seeded first in `(canonical, raw, index)` order (already a maximum matching when `NumericTolerance == 0`). Canonical ties (like `1` vs `1.0`) compute `RawForm` lazily only for tied groups, using an iterative stack that charges `MaxTraversalSteps`.
3. When `NumericTolerance > 0` and unmatched elements remain, an iterative DFS Kuhn augmenting-path search finds a true maximum matching (able to re-pair seeded elements so `[1, 2]` vs `[2.05, 1.05]` at tolerance `0.1` yields zero diffs), charging every candidate check to `MaxTraversalSteps`.
4. Leftovers are paired deterministically in canonical order: if `|primaryLeftovers| * |shadowLeftovers| <= 256`, speculative fewest-diffs pairing runs (restoring diff list, path stacks, and output-byte accounting after each probe, while keeping traversal steps charged); above 256 pairs, speculation is skipped and leftovers pair directly in canonical order.
5. `DiffRules.Validate()` rejects any rule naming a concrete index `[n]` beneath an order-insensitive array (including via wildcard unification such as `$.*[0].v` when `$.items` is unordered), because positional indices are ambiguous once elements are paired by match.

## 8. Why have three separate per-comparison budgets when `MaxBodyBytes` already caps input size?

**Answer:** Input size does not bound output size or CPU work. A 70 KB payload with three nested 6,000-character keys and 2,000 differing leaves would materialize ~72 MB of repeated path strings without an output cap, and an adversarial unordered array can trigger quadratic matching work. `Walker` enforces:
- `MaxDiffs` (default 1,000),
- `MaxOutputBytes` (default 1 MiB UTF-16 bytes, checked via incremental `_pathLength` before allocating path or example strings), and
- `MaxTraversalSteps` (default 2,000,000, covering structural walks, canonicalization, lazy `RawForm` tie-breaks, Kuhn matching, leftover pairing, and example rendering).

Exceeding any budget unwinds via a private `BudgetExceededException` to `Walker.Run`, which appends one uncharged `ComparisonTruncated` sentinel at `$` naming the budget, and `ShadowWorker` counts the job under `truncated` instead of `completed`. In `InMemoryDiffStore`, `ComparisonTruncated` is also exempt from the per-endpoint diff-key cap so truncation is never silently lost.

## 9. How do you handle privacy, credentials, and XSS across proxied traffic and diagnostics?

**Answer:**
- **Shadow replay:** `ShadowHeaders` allow-lists only `Accept`, `Accept-Language`, `Content-Type`, and `User-Agent`, and drops headers named by `Connection` (RFC 9110 section 7.6.1). `Authorization` and `Cookie` are never sent to the shadow.
- **Diagnostics auth:** `/shadowdiff` and `/shadowdiff/stats` require HTTP Basic auth with constant-time SHA-256 comparison (`CryptographicOperations.FixedTimeEquals`) against `DiagnosticsKey`, failing closed (401) when unset/empty. Unmatched `/shadowdiff/*` paths return 404 inside the group instead of falling through to YARP.
- **Browser Basic-auth bleed prevention:** Because browsers reuse Basic credentials across an origin's protection space (RFC 7617), `ShadowTeeMiddleware` checks `DiagnosticsAuthorization.ContainsCredential` (single, multi-value, and comma-joined `Authorization` headers) and strips `Authorization` if it matches `DiagnosticsKey`, leaving real upstream credentials intact.
- **Data minimization & redaction:** `RetainExamples` defaults to `false`, stripping literal values at store retention time (except recognized budget names on `ComparisonTruncated`). `RedactedPaths` and `IgnoredPaths` redact recursively inside `WriteDisplay` at any depth, including inside parent-level missing/extra/type-mismatch examples and redacted array lengths.
- **Logs & HTML:** Worker/client logs record method and decoded path only (never query strings); `DashboardRenderer` HTML-encodes every traffic-derived string with `HtmlEncoder.Default`. Its only JavaScript is two static constants (theme/language bootstrap and the pausable in-place refresh) that never contain traffic; refreshed HTML is re-fetched from the same server renderer, not built client-side.

**Honest limitation:** ShadowDiff does not terminate TLS, rate-limit Basic auth guesses, or auto-detect PII when `RetainExamples: true`. Production use requires TLS in front of the proxy and explicit redaction rules.

## 10. How did you handle percent-encoded paths like `%2F` and `PathBase` during replay?

**Answer:** ASP.NET Core decodes `HttpRequest.Path`, which blurs literal `%2F` vs `/` and `%2523` vs `%23`. `ShadowTeeMiddleware.CaptureEscapedPath` inspects `IHttpRequestFeature.RawTarget`, strips `Request.PathBase` segment by segment on decoded boundaries (including trailing-slash `PathBase` like `/api/` or `/`), unescapes the suffix while preserving `%2F`/`%2f` triplets, and checks exact ordinal equality against `Request.Path`. If everything aligns, `ShadowJob.EscapedPath` is preserved and replayed via `PathString.ToUriComponent()`. If earlier middleware rewrote `Path` or broke segment boundaries, `EscapedPath` is discarded and `HttpShadowClient` safely escapes literal `%` in `job.Path` before `ToUriComponent()`. Diagnostics and logs always use decoded `job.Path`.

## 11. What would you build next if this moved from MVP to production?

**Answer:** In priority order:
1. Per-route configuration (opt-in/opt-out, per-route diff rules, and YARP route-template endpoint keys instead of integer/GUID heuristics).
2. Persistent `IDiffStore` implementation (SQLite or PostgreSQL) and OpenTelemetry metrics/traces so multiple proxy replicas share state and integrate with existing monitoring.
3. Explicit sampling rate (shadow N% of traffic) and optional decompression of gzip/brotli responses before diffing.
4. Optional out-of-process worker or resource isolation if GC/CPU contention on the proxy becomes measurable under production traffic.
