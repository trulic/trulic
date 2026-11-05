#!/usr/bin/env bash
set -euo pipefail
helper=$(realpath "$(dirname "$0")/summarize.sh")
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cd "$tmp"
mkdir -p artifacts/ci-performance-telemetry
printf 'retained\n' > artifacts/ci-performance-telemetry/summary.md
truncate -s 134217729 artifacts/ci-performance-telemetry/huge.payload
bash "$helper" >/dev/null 2>&1
[[ -s artifacts/ci-performance-telemetry/summary.md ]]
[[ ! -e artifacts/ci-performance-telemetry/huge.payload ]]
printf '134217729\thuge.payload\n' > expected
cmp expected artifacts/ci-performance-telemetry/omitted.tsv
echo 'PASS: oversized input omitted, summary preserved, exact omission ledger'
