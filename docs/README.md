# ShadowDiff Documentation

This directory holds the technical reference for ShadowDiff, grounded in the current codebase (`src/ShadowDiff.Core`, `src/ShadowDiff.Proxy`, `demo/`, and `tests/`).

For an overview, quickstart, configuration table, and test summary, start with the root [README.md](../README.md).

## Contents

| Document | Covers |
|---|---|
| [architecture.md](architecture.md) | Component boundaries, request and background data flow, worker outcome state machine, and core algorithms (capped capture, drop accounting, exact JSON numbers, unordered array matching, comparison budgets, escaped path capture). |
| [decisions.md](decisions.md) | Major design choices, why they were made, alternatives rejected, and the trade-offs they carry. |
| [limitations.md](limitations.md) | Known MVP limits, scaling boundaries, security scope, unverified/environment-blocked items, and what ShadowDiff is not. |
| [interview-guide.md](interview-guide.md) | Likely technical interview questions with concise answers grounded in this implementation, plus follow-ups and honest limits. |

## Codebase map

- `src/ShadowDiff.Core/`: standalone semantic JSON diff engine, path parser/patterns, numeric comparison, redaction, and per-comparison budgets (no ASP.NET dependency).
- `src/ShadowDiff.Proxy/`: ASP.NET Core / YARP reverse proxy, tee middleware, bounded channel queue, background shadow worker, HTTP shadow client, in-memory diff store, Basic-auth diagnostics endpoints, and server-rendered HTML dashboard (light/dark theme, English/Bengali interface, pausable in-place refresh).
- `demo/LegacyApi/` and `demo/RewriteApi/`: standalone demo services where `RewriteApi` introduces three deliberate bugs plus per-request noise fields.
- `tests/`: xUnit test suites for Core (`ShadowDiff.Core.Tests`), Proxy (`ShadowDiff.Proxy.Tests`), and in-process three-service acceptance (`ShadowDiff.Acceptance.Tests`).
