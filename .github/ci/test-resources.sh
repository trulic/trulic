#!/usr/bin/env bash
set -euo pipefail
bash -n eng/ci-performance/abba.sh
helper=$(realpath eng/ci-performance/check-resources.sh)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/v1/cpu/child" "$tmp/v1/memory/child" "$tmp/v2/child"
printf '2:cpu:/child\n5:memory:/child\n' > "$tmp/proc1"
printf '0::/child\n' > "$tmp/proc2"
echo -1 > "$tmp/v1/cpu/cpu.cfs_quota_us"
echo 100000 > "$tmp/v1/cpu/cpu.cfs_period_us"
echo 200000 > "$tmp/v1/cpu/child/cpu.cfs_quota_us"
echo 100000 > "$tmp/v1/cpu/child/cpu.cfs_period_us"
echo 9223372036854771712 > "$tmp/v1/memory/memory.limit_in_bytes"
echo 8589934592 > "$tmp/v1/memory/child/memory.limit_in_bytes"
echo 'max 100000' > "$tmp/v2/cpu.max"
echo '200000 100000' > "$tmp/v2/child/cpu.max"
echo max > "$tmp/v2/memory.max"
echo 8589934592 > "$tmp/v2/child/memory.max"
for version in 1 2; do
    bash "$helper" "$tmp/proc$version" "$tmp/v$version" > "$tmp/actual"
    printf 'cgroup=v%s\ncpu_cores=2\nmemory_bytes=8589934592\n' "$version" > "$tmp/expected"
    cmp "$tmp/expected" "$tmp/actual"
done
rm "$tmp/v2/cpu.max" "$tmp/v2/memory.max"
bash "$helper" "$tmp/proc2" "$tmp/v2" > "$tmp/actual"
printf 'cgroup=v2\ncpu_cores=2\nmemory_bytes=8589934592\n' > "$tmp/expected"
cmp "$tmp/expected" "$tmp/actual"
echo 'max 100000' > "$tmp/v2/cpu.max"
echo max > "$tmp/v2/memory.max"
reject() {
    if bash "$helper" "$tmp/proc$1" "$tmp/v$1" > "$tmp/actual" 2> "$tmp/error"; then
        echo "Accepted invalid resource fixture: $2" >&2; exit 1
    fi
    [[ ! -s $tmp/actual ]]
    printf '%s\n' "$3" > "$tmp/expected-error"
    cmp "$tmp/expected-error" "$tmp/error"
}
mismatch='Expected two CPUs and 8 GiB; actual limits differ or are unknown'
echo 100000 > "$tmp/v1/cpu/cpu.cfs_quota_us"
reject 1 tighter-cpu-parent 'CPU quota is below two CPUs'
echo -1 > "$tmp/v1/cpu/cpu.cfs_quota_us"
echo -1 > "$tmp/v1/cpu/child/cpu.cfs_quota_us"
reject 1 unlimited-cpu "$mismatch"
echo 200000 > "$tmp/v1/cpu/child/cpu.cfs_quota_us"
echo 4294967296 > "$tmp/v1/memory/memory.limit_in_bytes"
reject 1 tighter-memory-parent "$mismatch"
echo '100000 100000' > "$tmp/v2/cpu.max"
reject 2 tighter-cpu-parent 'CPU quota is below two CPUs'
echo 'max 100000' > "$tmp/v2/cpu.max"
echo invalid > "$tmp/v2/child/memory.max"
reject 2 malformed-memory 'Memory limit unknown'
rm "$tmp/v2/child/memory.max"
reject 2 missing-memory 'Memory limit unknown'
echo max > "$tmp/v2/child/memory.max"
reject 2 unlimited-memory "$mismatch"
echo 8589934592 > "$tmp/v2/child/memory.max"
rm "$tmp/v2/child/cpu.max"
reject 2 missing-child-cpu 'CPU limit unknown'
echo '200000 100000' > "$tmp/v2/child/cpu.max"
echo 4294967296 > "$tmp/v2/memory.max"
reject 2 tighter-memory-parent "$mismatch"
echo max > "$tmp/v2/memory.max"
echo '200000 0' > "$tmp/v2/child/cpu.max"
reject 2 invalid-period 'CPU period unknown'
echo 'invalid 100000' > "$tmp/v2/child/cpu.max"
reject 2 invalid-quota 'CPU quota unknown'
echo 'PASS: 3 exact acceptances and 11 exact refusals across v1/v2 limits'
