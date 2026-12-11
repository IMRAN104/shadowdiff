#!/usr/bin/env bash
# ShadowDiff demo driver. It starts nothing; the three apps must already be running:
#
#   dotnet run --project demo/LegacyApi        # http://localhost:8081 (primary / "legacy")
#   dotnet run --project demo/RewriteApi       # http://localhost:8082 (shadow / "rewrite")
#   dotnet run --project src/ShadowDiff.Proxy  # http://localhost:8080 (the proxy)
#
# The diagnostics routes require a key: start the proxy with
#   ShadowDiff__DiagnosticsKey=demo-diagnostics-key dotnet run --project src/ShadowDiff.Proxy
# (or set DIAGNOSTICS_KEY here to the key the proxy was started with).
#
# Run each in its own terminal from the repo root (unset any HTTP proxy variables there too, see
# below). Then: ./scripts/demo.sh
#
# Environment:
#   PROXY_URL    proxy base URL     (default http://localhost:8080)
#   LEGACY_URL   legacy base URL    (default http://localhost:8081), only used for the health wait
#   REWRITE_URL  rewrite base URL   (default http://localhost:8082), only used for the health wait
#   ORDERS       orders 1..ORDERS   (default 5)
#   ROUNDS       request rounds     (default 3)
#   SETTLE_SECS  wait for the shadow worker before reading stats (default 2)
#   DIAGNOSTICS_KEY  Basic password for /shadowdiff routes (default demo-diagnostics-key)

set -euo pipefail

# An HTTP(S) proxy in the environment would intercept localhost calls; talk to loopback directly.
unset http_proxy https_proxy HTTP_PROXY HTTPS_PROXY ALL_PROXY all_proxy
export NO_PROXY=localhost,127.0.0.1
export no_proxy=$NO_PROXY

PROXY_URL=${PROXY_URL:-http://localhost:8080}
LEGACY_URL=${LEGACY_URL:-http://localhost:8081}
REWRITE_URL=${REWRITE_URL:-http://localhost:8082}
ORDERS=${ORDERS:-5}
ROUNDS=${ROUNDS:-3}
SETTLE_SECS=${SETTLE_SECS:-2}
DIAGNOSTICS_KEY=${DIAGNOSTICS_KEY:-demo-diagnostics-key}
DIAG_AUTH=(-u "ops:$DIAGNOSTICS_KEY")

wait_for() {
  local name=$1 url=$2
  shift 2
  for _ in $(seq 1 30); do
    if curl -fs -o /dev/null "$@" "$url"; then
      echo "ok: $name ($url)"
      return 0
    fi
    sleep 1
  done
  echo "error: $name not reachable at $url after 30 s; is it running?" >&2
  exit 1
}

echo "== waiting for services"
wait_for legacy "$LEGACY_URL/health"
wait_for rewrite "$REWRITE_URL/health"
wait_for proxy "$PROXY_URL/shadowdiff/stats" "${DIAG_AUTH[@]}"

echo "== sending traffic through the proxy ($ROUNDS rounds, orders 1..$ORDERS, /users)"
for round in $(seq 1 "$ROUNDS"); do
  for id in $(seq 1 "$ORDERS"); do
    curl -fsS -o /dev/null "$PROXY_URL/orders/$id"
  done
  curl -fsS -o /dev/null "$PROXY_URL/users"
  echo "round $round done"
done

echo "== sample primary response (served by legacy through the proxy)"
curl -fsS "$PROXY_URL/orders/1"
echo

# Non-idempotent methods are never shadowed. Legacy has no POST route, so a 404 is expected;
# the point is that the proxy counts it under skippedNonIdempotent.
echo "== one POST (never shadowed)"
post_status=$(curl -sS -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d '{}' "$PROXY_URL/orders")
echo "POST /orders -> HTTP $post_status"

echo "== waiting ${SETTLE_SECS}s for the shadow worker"
sleep "$SETTLE_SECS"

echo "== $PROXY_URL/shadowdiff/stats"
if command -v jq >/dev/null 2>&1; then
  curl -fsS "${DIAG_AUTH[@]}" "$PROXY_URL/shadowdiff/stats" | jq .
else
  curl -fsS "${DIAG_AUTH[@]}" "$PROXY_URL/shadowdiff/stats"
  echo
fi
echo "Dashboard: $PROXY_URL/shadowdiff (Basic auth: any user name, password \$DIAGNOSTICS_KEY)"
