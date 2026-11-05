#!/usr/bin/env bash
set -euo pipefail
helper=$(realpath "$(dirname "$0")/sample-resources.sh")
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/proc/self" "$tmp/cgroup/lane"
printf '0::/lane\n' > "$tmp/proc/self/cgroup"
printf '12 34\n' > "$tmp/proc/uptime"
printf 'usage_usec 123\nnr_throttled 4\n' > "$tmp/cgroup/lane/cpu.stat"
CI_PERF_SAMPLE_ONCE=1 bash "$helper" "$tmp/out" "$tmp/proc" "$tmp/cgroup"
grep -qx 'usage_usec 123' "$tmp/out"
grep -qx 'nr_throttled 4' "$tmp/out"
[[ $(grep -cx unknown "$tmp/out") == 12 ]]
[[ $(grep -c '^sample=' "$tmp/out") == 1 ]]
truncate -s 8388608 "$tmp/capped"
CI_PERF_SAMPLE_ONCE=1 bash "$helper" "$tmp/capped" "$tmp/proc" "$tmp/cgroup"
[[ $(wc -c < "$tmp/capped") == 8388608 ]]
echo 'PASS: scope, missing counters, one snapshot and cap'

