#!/usr/bin/env bash
# Commands are scripts, never evaluated strings. Limits must be observable in cgroup v1 or v2.
set -euo pipefail
[[ $# == 3 ]] || { echo 'usage: abba.sh baseline.sh candidate.sh output-directory' >&2; exit 2; }
bash "$(dirname "$0")/check-resources.sh"
[[ $(nproc) -ge 2 ]]
[[ ${TRULIC_GRIDS:-} == sampled || ${TRULIC_GRIDS:-} == full ]]
command -v dotnet
out=$(realpath -m "$3")
[[ ! -e $out ]] || { echo 'Use a fresh result directory.' >&2; exit 2; }
mkdir -p "$out"
dotnet --info > "$out/dotnet.txt"
bash "$(dirname "$0")/check-resources.sh" > "$out/limits.txt"
cat /proc/self/cgroup > "$out/cgroup.txt"
lscpu > "$out/cpu.txt"
taskset -pc $$ > "$out/affinity.txt"
cat /proc/meminfo > "$out/memory.txt"
git rev-parse HEAD > "$out/source.txt"
git diff --binary HEAD > "$out/dirty.patch"
for run in baseline-1 candidate-1 candidate-2 baseline-2; do
    script=$1
    [[ $run != candidate-* ]] || script=$2
    mkdir "$out/$run"
    sha256sum "$script" > "$out/$run/command.sha256"
    cp "$script" "$out/$run/command.sh"
    git rev-parse HEAD > "$out/$run/source-before.txt"
    git diff --binary HEAD > "$out/$run/dirty-before.patch"
    # Workloads must direct their TRX files here and preserve their command exit.
    export CI_PERF_RESULTS="$out/$run"
    /usr/bin/time -o "$out/$run/time.txt" -v bash -e "$script" > "$out/$run/stdout.txt" 2> "$out/$run/stderr.txt"
    git rev-parse HEAD > "$out/$run/source-after.txt"
    git diff --binary HEAD > "$out/$run/dirty-after.patch"
done
helper=$(dirname "$0")/compare.cs
for run in candidate-1 candidate-2 baseline-2; do
    dotnet run "$helper" -- "$out/baseline-1" "$out/$run" > "$out/$run/population.json"
done
