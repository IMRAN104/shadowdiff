# Limitations, Scaling, and Security Scope

ShadowDiff is a portfolio-sized MVP built to demonstrate safe HTTP traffic shadowing and semantic JSON diffing in .NET 10. This document states where the current implementation stops, what it cannot safely do, and what remains unverified in this environment.

## What ShadowDiff is not

- **Not a production-hardened API gateway or WAF.** It wraps YARP's default catch-all route without rate limiting, circuit breakers, request transformation pipelines, TLS termination automation, or multi-tenant routing.
- **Not a distributed observability platform.** There is no persistent database, no cluster-wide aggregation, no Prometheus/OpenTelemetry exporter, and no alerting or trend history.
- **Not a write-path testing tool.** Mutating HTTP methods (`POST`, `PUT`, `PATCH`, `DELETE`) are deliberately excluded.
- **Not an automatic noise detector.** Unlike Diffy (which compares two legacy instances to infer volatile fields), ShadowDiff requires operators to configure `IgnoredPaths`, `OrderInsensitiveArrayPaths`, and `NumericTolerance`.
- **Not a general binary/HTML/XML diff engine.** Only identity-encoded JSON responses (`application/json` and `application/*+json`) are structurally compared.

## Functional limitations

1. **In-memory, process-local storage (`InMemoryDiffStore`).**
   - All counters and aggregated diffs live in process memory and are lost on restart.
   - Running multiple proxy replicas produces independent partial reports with no cross-replica merge.
   - Store cardinality is soft-capped at 1,000 endpoints (`DefaultMaxEndpoints`) and 1,000 `(path, kind)` diff keys per endpoint (`DefaultMaxDiffKeysPerEndpoint`). Because checks use `ConcurrentDictionary.Count` without a global lock, concurrent inserts can slightly overshoot the cap. `ComparisonTruncated` markers are exempt from the per-endpoint diff-key cap. Overflowing records are dropped and counted under `rejectedRecords`.

2. **Asynchronous replay timing skew.**
   - Shadow replay occurs after the primary response completes and the job passes through `ShadowQueue`.
   - Values that change between the primary call and the shadow replay (inventory counts, balances, "last modified" timestamps, live feeds) will show up as drift unless listed in `IgnoredPaths`.

3. **Idempotent methods only, with no per-route exclusions.**
   - Only `GET`, `HEAD`, and `OPTIONS` (or a configured subset) can be shadowed.
   - If a legacy service implements a `GET` endpoint with side effects, ShadowDiff cannot detect that and will replay it. There is currently no per-route opt-in or opt-out list.

4. **Global diff rules only.**
   - `IgnoredPaths`, `OrderInsensitiveArrayPaths`, `RedactedPaths`, and `NumericTolerance` apply to every shadowed endpoint. You cannot set `OrderInsensitiveArrayPaths: ["$"]` for `/users` without applying it to any other endpoint that returns a root array.

5. **Compressed and non-JSON responses are not body-diffed.**
   - `ResponseComparability` requires `Content-Encoding` to be absent or `identity`, and `Content-Type` to be `application/json` or `application/*+json`.
   - Because YARP forwards the client's `Accept-Encoding` header to the legacy upstream and `HttpShadowClient` disables `AutomaticDecompression`, compressed responses (gzip, br, deflate) are counted under `skippedNonJson` when status codes match.
   - Status-code mismatches are still reported at `$` (`HTTP X` vs `HTTP Y`) regardless of body type, encoding, or size.

6. **Heuristic endpoint normalization.**
   - `EndpointNormalizer` replaces all-ASCII-digit segments and GUID segments (length >= 32, `Guid.TryParse`) with `{id}`.
   - Slugs, base64/ULID/UUID-prefixed IDs (such as `ord_123`), or composite keys are not normalized and create separate endpoint entries until `DefaultMaxEndpoints` (1,000) is reached.

7. **Startup-only configuration.**
   - `ShadowDiffOptions` is resolved through singleton `IOptions<ShadowDiffOptions>` and validated once at startup (`ValidateOnStart`). Changing rules, `DiagnosticsKey`, or `RetainExamples` requires restarting the proxy.
   - `DiffRules.MaxDepth` (default 64, hard cap 1,024) and `DiffRules.MaxValueLength` (default 256 characters) are library-level properties and are not exposed as `ShadowDiffOptions` configuration keys.

8. **Silent drops for aborted or incompletely read requests.**
   - Requests where `context.RequestAborted` is cancelled, where the downstream pipeline does not read a request body to EOF (or stops before declared `Content-Length`), where the queue is closed on shutdown, or jobs remaining in the queue when `ShadowWorker` stops are discarded without incrementing skip counters (documented in `ShadowMetrics`).

9. **Duplicate JSON object keys.**
   - RFC 8259 permits duplicate keys with undefined semantics. `JsonDiffEngine` resolves them deterministically using last-value-wins (keeping the first occurrence's key order). If legacy and rewrite emit duplicate keys differently, ShadowDiff compares only the resolved last values.

10. **Numeric tolerance type bound.**
    - While compared JSON numbers can have arbitrary magnitude and exponent size, `NumericTolerance` is a `decimal`, so the configured tolerance cannot exceed `decimal.MaxValue` (~7.92e28) or express precision finer than 28 to 29 significant digits.

## Scaling and resource boundaries

| Dimension | Current bound / behavior | Implication |
|---|---|---|
| Shadow concurrency | Single `ShadowWorker` (`SingleReader = true`), 1 in-flight shadow call | Shadow throughput is bounded by `1 / avg_shadow_latency`. Under high request rate or slow rewrite, `ShadowQueue` fills and sheds excess traffic via `DropWrite` (`dropped`). There is no fixed percentage sampling rate. |
| Queued body memory | `QueueCapacity * 2 * MaxBodyBytes` worst case (default `100 * 2 * 1 MiB = 200 MiB`) | Raising `QueueCapacity` (max 100,000) and `MaxBodyBytes` (max 64 MiB) together without sizing RAM can exhaust process memory. |
| Hot-path overhead | In-memory copy up to `MaxBodyBytes` per side, header copy, `TryEnqueue`, shared process CPU/GC/thread pool | No shadow I/O or `await` on shadow work runs on the request thread, but heavy worker diffing or GC pressure still shares the same .NET process as YARP. |
| Per-comparison cost | `MaxDiffsPerComparison` (1,000), `MaxComparisonOutputBytes` (1 MiB UTF-16), `MaxComparisonSteps` (2,000,000), 256-pair leftover speculation cap | Protects the shared process from memory/CPU exhaustion on adversarial or wide payloads; comparisons hitting any budget stop early and count as `truncated`. |
| Store memory | Soft cap of 1,000 endpoints x 1,000 diff keys per endpoint; examples capped at 256 chars (`MaxValueLength`) when `RetainExamples` is enabled | Bounds long-running memory growth; high-cardinality unnormalized paths hit `rejectedRecords`. |
| Shadow connection pooling | `SocketsHttpHandler.PooledConnectionLifetime = 2 min` | Handles DNS rotation for the rewrite service, while keeping connections pooled for the single worker. |

## Security scope

### What ShadowDiff enforces

- **No credential forwarding to shadow:** `ShadowHeaders` forwards only `Accept`, `Accept-Language`, `Content-Type`, and `User-Agent`, and drops any header nominated in `Connection` (RFC 9110 section 7.6.1). `Authorization` and `Cookie` are never sent to the shadow service.
- **No diagnostics credential leakage to primary:** `ShadowTeeMiddleware` checks `DiagnosticsAuthorization.ContainsCredential` across single-value, multi-value, and comma-joined `Authorization` headers and strips `Authorization` if it carries `DiagnosticsKey`, leaving unrelated upstream credentials intact.
- **Fail-closed diagnostics auth:** `/shadowdiff`, `/shadowdiff/stats`, and `/shadowdiff/{**rest}` require HTTP Basic auth with constant-time SHA-256 comparison (`CryptographicOperations.FixedTimeEquals`). Unset or empty `DiagnosticsKey` rejects all requests with `401 Unauthorized`; whitespace-only keys fail startup validation. Unmatched `/shadowdiff/*` paths return `404` inside the diagnostics group instead of proxying to legacy.
- **Privacy defaults and redaction:** `RetainExamples` defaults to `false` (stripping payloads at retention time while allowing only recognized `ComparisonTruncationReason` names on `ComparisonTruncated` markers). `RedactedPaths` and `IgnoredPaths` redact recursively during example rendering.
- **Log hygiene:** Failure and debug logs in `ShadowWorker` and `HttpShadowClient` bind method and decoded path only, never query strings (which can carry API keys or signed tokens). `ShadowDiffOptionsValidator` rejects userinfo, query, and fragment in `ShadowBaseUrl` and never echoes embedded credentials in validation errors.
- **XSS defense on dashboard:** `DashboardRenderer` HTML-encodes every traffic-derived value (endpoint keys, JSON paths, examples, timestamps) with `HtmlEncoder.Default`, including attribute values. The page's scripts are fixed constants with no interpolated data; the in-place refresh imports only the server-rendered, already-encoded regions and strips any `<script>` from them.
- **Container defaults:** Dockerfiles run as non-root `$APP_UID` (UID 1654); `docker-compose.yml` publishes all ports on `127.0.0.1` only.

### What ShadowDiff does NOT provide (operator responsibility)

- **No TLS termination or HTTPS enforcement:** HTTP Basic auth sends `DiagnosticsKey` in base64; deploying outside loopback without TLS (e.g., behind a TLS-terminating ingress or private VPN) exposes the key on the wire.
- **No brute-force rate limiting or multi-user RBAC:** Diagnostics uses a single shared secret (`DiagnosticsKey`) with no lockout or audit log.
- **No authenticated shadow replay:** Endpoints on the rewrite service that require user `Authorization` or `Cookie` headers will fail or return 401/403 against the shadow unless the shadow environment handles auth separately (e.g., isolated test auth or service-level header injection outside ShadowDiff).
- **No PII auto-detection:** If you enable `RetainExamples: true`, any non-redacted field in captured JSON responses can be stored in memory and shown on `/shadowdiff` and `/shadowdiff/stats`.
- **Single-key stripping removes the whole `Authorization` header:** If a malformed request combines an upstream credential and the diagnostics key in a multi-value or comma-joined `Authorization` header, the entire header is stripped before forwarding.

## Unverified and environment-blocked items

- **Docker Compose and container builds in this environment:** The Docker CLI and Compose plugin are installed here and `docker compose config --quiet` exits 0 on `docker-compose.yml`, but no Docker daemon is reachable (`/var/run/docker.sock` does not exist). So `docker compose build`, `docker compose up` and a `./scripts/demo.sh` run against the containers have never been executed in this environment. That includes the `docker-compose.yml` setting where `proxy` waits on `rewrite` with `condition: service_started` instead of `service_healthy`, and the container health checks. The CI workflow (`.github/workflows/ci.yml`) defines `docker compose config --quiet` and `docker compose build` steps, but this repository snapshot has no recorded CI run, so treat them as defined, not as passing. End-to-end `docker compose up` + `./scripts/demo.sh` is manual.
- **No coverage percentage is recorded:** The test projects reference `coverlet.collector` and CI collects Cobertura reports, but no coverage figure from a run is quoted anywhere in this repository, and none is claimed here.
- **Automated acceptance runs in-process:** `tests/ShadowDiff.Acceptance.Tests` hosts the real `LegacyApi`, `RewriteApi`, and `ShadowDiff.Proxy` programs via `WebApplicationFactory` / `TestServer` over in-memory HTTP handlers rather than live containers or TCP sockets (except 16 `DiagnosticsAuthTests` cases in `ShadowDiff.Proxy.Tests` which bind an ephemeral loopback Kestrel port `127.0.0.1:0`).
- **No bundled benchmark numbers:** Latency and throughput are intentionally not quoted because they depend on hardware, OS, payload shape, and upstream latency. Use `./scripts/load.sh` or `hey`/`k6` on your target host.
