# Design Decisions

This document records the major architectural and implementation choices in ShadowDiff, the alternatives considered, and the trade-offs accepted.

## 1. Reverse proxy boundary (YARP) instead of in-process experiments

- **Choice:** Run ShadowDiff as an HTTP reverse proxy on YARP (`Yarp.ReverseProxy` 2.3.0) in front of the legacy service, mirroring traffic to the rewrite over HTTP.
- **Why:** The motivating migration is .NET Framework to .NET 10, where legacy and rewritten code cannot be loaded into one process. Operating at the HTTP boundary requires zero code changes in either service and tests serialization, routing, and status codes end to end.
- **Alternatives rejected:**
  - In-process experiment wrappers (Scientist / Scientist.NET): require both implementations in the same runtime and code edits at every call site.
  - Packet capture / tap mirroring: requires out-of-band TCP reassembly and TLS termination handling, and cannot easily share ASP.NET Core / YARP routing configuration.
- **Trade-off:** Live traffic pays one extra reverse-proxy hop, and visibility stops at HTTP status codes and JSON bodies (no internal method-level timing or state inspection).

## 2. Explicit diff rules instead of dual-legacy noise discovery

- **Choice:** Filter expected per-request variance with explicit configuration (`IgnoredPaths`, `OrderInsensitiveArrayPaths`, `RedactedPaths`, `NumericTolerance`).
- **Why:** Running a second legacy instance (as Twitter Diffy does) doubles legacy operational footprint and still cannot distinguish all nondeterministic responses without statistical heuristics. Explicit rules are cheap to run and make every suppressed difference auditable in config.
- **Alternatives rejected:** Sending every request to two legacy instances plus one rewrite instance and auto-subtracting legacy-vs-legacy noise.
- **Trade-off:** Teams must identify and list noisy fields (such as timestamps and request IDs). Unconfigured dynamic fields appear as drift until added to `IgnoredPaths`.

## 3. Bounded `DropWrite` channel and single background worker

- **Choice:** Decouple the request path from shadow execution with `Channel.CreateBounded<ShadowJob>` configured with `BoundedChannelFullMode.DropWrite`, `SingleReader = true`, `SingleWriter = false`, and `AllowSynchronousContinuations = false`, drained by one `ShadowWorker` (`BackgroundService`).
- **Why:** The shadow service is under test and most likely to stall or fail. `TryEnqueue` is synchronous and never blocks the request thread. Shedding the newest job (`DropWrite`) keeps queued work intact and bounds queued body memory to `QueueCapacity * 2 * MaxBodyBytes`. A single consumer keeps shadow load strictly bounded to one in-flight request at a time.
- **Alternatives rejected:**
  - `BoundedChannelFullMode.Wait`: applies backpressure directly to live client requests, letting a broken shadow cause a primary outage.
  - Unbounded channel: turns a slow shadow into unbounded memory growth in the proxy.
  - Parallel worker pool: can amplify traffic spikes against an unstable rewrite service and increases in-process GC/CPU contention on the proxy.
- **Trade-off:** Shadow comparison throughput is capped at one exchange at a time, and under sustained load a growing fraction of traffic is dropped (`dropped`) rather than sampled at a fixed rate.

## 4. Pass-through stream capture instead of request/response buffering

- **Choice:** Wrap `request.Body` in `CapturingReadStream` (only when `MayHaveBody` is true) and `response.Body` in `CapturingStream`, backed by `CappedBodyBuffer` (initial allocation `min(limit, 16 KiB)`, doubling up to `MaxBodyBytes`, read clamped to 64 KiB).
- **Why:** Avoids pre-reading the request before forwarding, avoids disk spooling, works on non-seekable streams, avoids cap-sized allocations for small bodies, and releases the backing array immediately on overflow while continuing to stream to the client/upstream.
- **Alternatives rejected:**
  - `HttpRequest.EnableBuffering()`: buffers ahead of forwarding and may spool to temporary files on disk.
  - Pre-allocating `MaxBodyBytes` per request: wastes memory on small JSON responses and increases GC pressure.
- **Trade-off:** Requests still pay one in-memory copy per side up to `MaxBodyBytes`, and a request body that downstream does not read to EOF (or declared `Content-Length`) is not shadowed.

## 5. Strict idempotent-only method policy enforced at startup

- **Choice:** Only `GET`, `HEAD`, and `OPTIONS` are ever allowed (`ShadowDiffOptions.IdempotentMethods`). `ShadowDiffOptionsValidator` runs via `ValidateOnStart()` and refuses startup if `ShadowedMethods` contains anything else.
- **Why:** Replaying state-changing methods (`POST`, `PUT`, `PATCH`, `DELETE`) against a rewrite service risks duplicate side effects (double charges, duplicate records, external webhooks). Failing fast at startup ensures a config mistake cannot silently enable write replay.
- **Alternatives rejected:** Allowing arbitrary methods via configuration flag or logging a warning and continuing.
- **Trade-off:** Write endpoints cannot be validated with ShadowDiff. Also, HTTP idempotency is a contract rather than a runtime guarantee: a legacy `GET` endpoint that mutates state will still mutate when replayed.

## 6. Status-first comparison precedence and status-only jobs

- **Choice:** Even when a primary response is non-JSON or exceeds `MaxBodyBytes`, `ShadowTeeMiddleware` still enqueues a status-only `ShadowJob` (`PrimaryBodyState.NotJson` / `TooLarge`, empty `PrimaryBody`). `ShadowWorker` compares HTTP status codes first and records a single `ValueMismatch` at `$` (`HTTP X` vs `HTTP Y`) before applying body skips or body-read-failure checks.
- **Why:** A status code change (for example legacy HTML 500 vs rewrite JSON 200, or JSON 200 vs oversized 500) is a major migration bug that would be hidden if non-JSON or oversized primary responses were skipped in the tee. Skipping body diffing when statuses differ avoids noisy field diffs between an error payload and a success payload.
- **Alternatives rejected:** Skipping non-JSON/oversize primary responses in `ShadowTeeMiddleware`; comparing bodies even when status codes disagree.
- **Trade-off:** Non-JSON and oversized primary requests still trigger a shadow HTTP call just to observe the shadow status code.

## 7. Single linked deadline on `HttpShadowClient`

- **Choice:** Configure the named `shadow` `HttpClient` with `Timeout = Timeout.InfiniteTimeSpan` and enforce `ShadowTimeout` with one per-call `CancellationTokenSource(_timeout, _time)` linked to the worker's `stoppingToken`, covering send, response headers (`ResponseHeadersRead`), and all body reads.
- **Why:** A rewrite that returns headers promptly and then stalls its response body would wedge the single worker indefinitely if only header send were timed out. Setting `HttpClient.Timeout = InfiniteTimeSpan` avoids a race where `HttpClient`'s internal timer throws a raw `TaskCanceledException` instead of `TimeoutException`, and accepting `TimeProvider` makes timeout tests deterministic without sleeping.
- **Alternatives rejected:** Relying on `HttpClient.Timeout` alone (does not work cleanly with `ResponseHeadersRead` body reads and races a linked CTS); hardcoding `Task.Delay` / wall-clock timers.
- **Trade-off:** Requires explicit cancellation attribution in `SendCoreAsync` so `IOException` raised by an aborted stream when the deadline fires still maps to `TimeoutException` (or caller `OperationCanceledException`) rather than `BodyReadFailed`.

## 8. Exact token-based `JsonNumber` instead of `double` or `decimal`

- **Choice:** Parse raw JSON number tokens into `JsonNumber(sign, trimmedDigits, BigInteger exp)` and evaluate `|a - b| <= tolerance` via a segmented digit-position walk (`CompareSumMinusNumber`) whose time and memory are O(total significand digits).
- **Why:** `double` loses integer precision past 2^53 and collapses exponents beyond +/-308 to infinity/zero. `decimal` overflows beyond ~7.9e28 and underflows small exponents to zero. Naive `BigInteger` scaling by `10^exp` allows `1e100000000` to exhaust memory and CPU.
- **Alternatives rejected:** `double` comparison, `decimal` with `double` fallback, `BigInteger` scaling.
- **Trade-off:** Adds custom numeric comparison code to maintain, while `NumericTolerance` itself is typed as `decimal` (bounding the configured tolerance to ~7.9e28, though compared values can be of arbitrary magnitude).

## 9. Deterministic unordered array matching with a 256-pair speculation cap

- **Choice:** Compare arrays by index by default. For configured `OrderInsensitiveArrayPaths`, seed exact canonical matches first, run iterative DFS Kuhn augmenting-path matching when `NumericTolerance > 0`, break canonical ties lazily with step-charged `RawForm`, and pair remaining leftovers with speculative fewest-diffs matching when `|primaryLeftovers| * |shadowLeftovers| <= 256` (otherwise pair directly in canonical order). Reject rules naming concrete indices `[n]` beneath an order-insensitive array at validation time.
- **Why:** Order changes are real bugs for UIs or paginated clients unless opted out. When opted out, both the equivalence verdict and the reported diffs must be independent of element order on either side, without allowing adversarial arrays to hang the worker.
- **Alternatives rejected:** Greedy nearest-match pairing (fails under numeric tolerance when an earlier exact match blocks a global maximum matching); unbounded O(N^2) speculative pairing on large arrays (CPU DoS); allowing `[0]` rules beneath unordered arrays (ambiguous once elements are paired by value).
- **Trade-off:** Above 256 leftover pairs, fallback canonical pairing can produce more diffs than an optimal pairing, and nested unordered arrays with large duplicate sets still spend `MaxTraversalSteps` budget.

## 10. Per-comparison budgets and uncharged `ComparisonTruncated` sentinel

- **Choice:** Enforce `MaxDiffs`, `MaxOutputBytes` (UTF-16 bytes checked before allocating paths/examples), and `MaxTraversalSteps` inside `Walker`. On overflow, stop immediately and append one uncharged `ComparisonTruncated` sentinel at `$` (also exempt from `InMemoryDiffStore`'s per-endpoint key cap), counting the job under `truncated` instead of `completed`.
- **Why:** Because the worker runs inside the proxy process, `MaxBodyBytes` alone cannot prevent memory amplification (long repeated property prefixes across thousands of leaves) or CPU stalls. An explicit sentinel prevents truncated runs from looking complete.
- **Alternatives rejected:** Relying only on `MaxBodyBytes`; silently capping diff lists; moving diffing to a separate worker service.
- **Trade-off:** Hostile or hugely divergent payloads produce partial reports (`truncated`) instead of full diffs.

## 11. Privacy-by-default diagnostics and credential isolation

- **Choice:**
  - `RetainExamples` defaults to `false`: `InMemoryDiffStore` strips literal payloads at retention time (keeping only recognized `ComparisonTruncationReason` names on `ComparisonTruncated` markers).
  - `RedactedPaths` and `IgnoredPaths` redact recursively inside `WriteDisplay` at any depth, including inside parent-level `MissingInShadow` / `ExtraInShadow` / `TypeMismatch` / `NullMismatch` examples and redacted `ArrayLengthMismatch` counts.
  - `/shadowdiff` and `/shadowdiff/stats` require HTTP Basic auth with constant-time SHA-256 comparison against `DiagnosticsKey` and fail closed (401) when unset/empty; unmatched `/shadowdiff/*` paths return 404 inside the diagnostics group instead of falling through to YARP.
  - `ShadowTeeMiddleware` strips `Authorization` if it contains `DiagnosticsKey` (single, multi-value, or comma-joined) before forwarding to the primary upstream.
  - Worker and client log templates bind method and decoded path only, never query strings.
- **Why:** Live traffic contains credentials, tokens, and PII. Capturing and serving examples without opt-in or auth would turn a migration proxy into a data-exposure surface.
- **Alternatives rejected:** Anonymous diagnostics endpoints; retaining examples by default; leaf-only redaction.
- **Trade-off:** Extra startup configuration (`ShadowDiff__DiagnosticsKey`) is required to inspect diagnostics, and literal diff values require opting into `RetainExamples: true`.

## 12. Standalone `ShadowDiff.Core` library and storage/client interfaces

- **Choice:** Keep `ShadowDiff.Core` free of ASP.NET/YARP dependencies and isolate proxy storage (`IDiffStore`) and replay (`IShadowClient`) behind interfaces, with `TimeProvider` injected rather than calling `DateTimeOffset.UtcNow` directly.
- **Why:** Enables reusing the diff engine outside the proxy (tests, CLI tools, CI checks), allows deterministic unit tests (`FakeTimeProvider`, fake clients), and keeps persistent storage (e.g., SQLite) a drop-in `IDiffStore` implementation without changing the worker or dashboard.
- **Alternatives rejected:** Coupling diffing directly to `HttpContext` or hardcoding static storage/clocks.
- **Trade-off:** Slightly more DI wiring and constructor null-guard boilerplate.
