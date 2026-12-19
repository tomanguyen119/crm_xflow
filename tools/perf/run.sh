#!/usr/bin/env bash
# Runs tools/perf/crm-perf.js with the grafana/k6 docker image (host network, so PERF_BASE_URL=http://localhost:<port> works).
#   PERF_BASE_URL=http://localhost:5080 PERF_EMAIL=admin@example.com PERF_PASSWORD=... tools/perf/run.sh [extra k6 args]
set -euo pipefail
cd "$(dirname "$0")/../.."
mkdir -p tools/perf/results
: "${PERF_EMAIL:?set PERF_EMAIL}" "${PERF_PASSWORD:?set PERF_PASSWORD}"
if command -v k6 >/dev/null; then exec k6 run "$@" tools/perf/crm-perf.js; fi
exec docker run --rm --network host -u "$(id -u):$(id -g)" -v "$PWD:/work" -w /work \
  -e PERF_BASE_URL -e PERF_EMAIL -e PERF_PASSWORD -e PERF_VUS -e PERF_INTAKE_VUS -e PERF_DURATION -e PERF_SEED_LEADS -e PERF_SCENARIOS -e PERF_SUMMARY_FILE \
  "grafana/k6:${K6_TAG:-latest}" run "$@" tools/perf/crm-perf.js
