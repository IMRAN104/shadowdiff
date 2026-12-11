#!/usr/bin/env bash
# Measure ShadowDiff's overhead on YOUR machine: the same GET sent N times directly to legacy and
# N times through the proxy, with curl's per-request time_total summarised (avg, p50, p95, max).
# The project quotes no latency numbers because they depend on hardware, OS and load.
#
# Prereq: legacy, rewrite and proxy running (docker compose up, or the three dotnet run terminals).
#
# Environment:
#   PROXY_URL   proxy base URL   (default http://localhost:8080)
#   LEGACY_URL  legacy base URL  (default http://localhost:8081)
#   REQ_PATH    request path     (default /orders/1)
#   N           requests per run (default 200)
#   DIAGNOSTICS_KEY  Basic password for /shadowdiff/stats (default demo-diagnostics-key,
#                    the key the docker compose demo configures)
#
# Sequential curl is a rough tool (one request at a time, a new TCP connection per request). For concurrent load use
# a real generator against both URLs and compare:
#   hey -n 10000 -c 50 http://localhost:8081/orders/1      # direct
#   hey -n 10000 -c 50 http://localhost:8080/orders/1      # through the proxy
#   k6 run -e URL=http://localhost:8080/orders/1 script.js  # script.js: export default () => http.get(__ENV.URL)
# Afterwards check /shadowdiff/stats: "dropped" > 0 means the bounded queue shed shadow work
# instead of slowing the primary path.

set -euo pipefail

unset http_proxy https_proxy HTTP_PROXY HTTPS_PROXY ALL_PROXY all_proxy
export NO_PROXY=localhost,127.0.0.1 no_proxy=localhost,127.0.0.1

PROXY_URL=${PROXY_URL:-http://localhost:8080}
LEGACY_URL=${LEGACY_URL:-http://localhost:8081}
REQ_PATH=${REQ_PATH:-/orders/1}
N=${N:-200}
DIAGNOSTICS_KEY=${DIAGNOSTICS_KEY:-demo-diagnostics-key}

measure() {
  local label=$1 url=$2
  curl -fsS -o /dev/null "$url" # warm-up (connection pools, JIT)
  for _ in $(seq 1 "$N"); do
    curl -fsS -o /dev/null -w '%{time_total}\n' "$url"
  done | sort -n | awk -v label="$label" -v url="$url" '
    { t[NR] = $1; sum += $1 }
    END {
      p50 = t[int((NR - 1) * 0.50) + 1]; p95 = t[int((NR - 1) * 0.95) + 1]
      printf "%-7s %-40s n=%d avg=%.2fms p50=%.2fms p95=%.2fms max=%.2fms\n",
        label, url, NR, sum / NR * 1000, p50 * 1000, p95 * 1000, t[NR] * 1000
    }'
}

echo "== $N sequential GETs of $REQ_PATH per target"
measure direct "$LEGACY_URL$REQ_PATH"
measure proxy "$PROXY_URL$REQ_PATH"

echo "== shadow counters"
if command -v jq >/dev/null 2>&1; then
  curl -fsS -u "ops:$DIAGNOSTICS_KEY" "$PROXY_URL/shadowdiff/stats" | jq .counters
else
  curl -fsS -u "ops:$DIAGNOSTICS_KEY" "$PROXY_URL/shadowdiff/stats"
  echo
fi
