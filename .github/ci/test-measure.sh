#!/usr/bin/env bash
set -euo pipefail
helper=$(realpath "$(dirname "$0")/measure.sh")
tmp=$(mktemp -d)
trap 'if [[ -n ${cancel_group:-} ]]; then kill -KILL -- "-$cancel_group" 2>/dev/null || true; fi; rm -rf "$tmp"' EXIT
cd "$tmp"
printf '[[ $MSBUILDLOGALLENVIRONMENTVARIABLES == 0 ]]\nprintf "stdout\\n"\nprintf "stderr\\n" >&2\nexit 37\n' > command.sh
# A fixed clock makes expiry tests independent of when CI runs.
mkdir fake
cat > fake/date <<'EOF'
#!/bin/bash
if [[ $1 == +%s ]]; then echo "${TEST_NOW}"; else /bin/date "$@"; fi
EOF
chmod +x fake/date
printf '#!/bin/bash\nexit 19\n' > fake/lscpu
chmod +x fake/lscpu
export PATH="$tmp/fake:$PATH" TEST_NOW=1793700000 CI_PERF_ROOT="$tmp/results" MSBUILDLOGALLENVIRONMENTVARIABLES=1
check() {
    local expected=$1
    set +e
    bash "$helper" command.sh > actual.out 2> actual.err
    actual=$?
    set -e
    [[ $actual == "$expected" ]]
    printf 'stdout\n' > expected.out
    printf 'stderr\n' > expected.err
    cmp expected.out actual.out
    cmp expected.err actual.err
}
check 37
printf 'printf "%%s\\n" "$CI_PERF_TEST_ARGS" "$CI_PERF_BUILD_ARGS"\n' > flags.sh
for invocation in 1 2; do
    export CI_PERF_ROOT="$tmp/flags-$invocation"
    bash "$helper" flags.sh > actual.flags
    mapfile -t probes < <(find "$CI_PERF_ROOT" -maxdepth 1 -type f -name 'step.????????')
    [[ ${#probes[@]} == 1 ]]
    probe=$(basename "${probes[0]}")
    [[ $probe != "${previous_probe:-}" ]]
    previous_probe=$probe
    printf '%s\n' "--logger trx --results-directory $CI_PERF_ROOT/trx/$probe" "-bl:$CI_PERF_ROOT/$probe.binlog;ProjectImports=None -p:ReportAnalyzer=true" > expected.flags
    cmp expected.flags actual.flags
done
export CI_PERF_ROOT="$tmp/results"
export TEST_NOW=1793692800
check 37
export TEST_NOW=1793700000
rm -rf results
printf 'source %q\nprintf "stdout\\n"\nprintf "stderr\\n" >&2\nexit 37\n' "$helper" > sourced.sh
set +e
bash -e sourced.sh > actual.out 2> actual.err
actual=$?
set -e
[[ $actual == 37 ]]
cmp expected.out actual.out
cmp expected.err actual.err
[[ $(find results -name 'step.????????' | wc -l) == 1 ]]
grep -qx 'exit=37' results/step.????????
grep -Eq '^wall_seconds=[0-9]+\.[0-9]+$' results/step.????????
printf '%s\n' action exit filesystem_inputs filesystem_outputs major_faults max_process_rss_kib minor_faults script_sha256 started_utc system_seconds user_seconds wall_seconds > expected.keys
grep '=' results/step.???????? | cut -d= -f1 | LC_ALL=C sort > actual.keys
cmp expected.keys actual.keys
for mode in disabled before expired after clock; do
    rm -rf results
    printf '[[ -z $CI_PERF_TEST_ARGS && -z $CI_PERF_BUILD_ARGS ]]\nprintf "stdout\\n"\nprintf "stderr\\n" >&2\nexit 37\n' > command.sh
    export CI_PERF_TEST_ARGS=stale CI_PERF_BUILD_ARGS=stale
    export TEST_NOW=1793700000 CI_PERF_DISABLED=0
    case $mode in disabled) export CI_PERF_DISABLED=1;; before) export TEST_NOW=1793692799;; expired) export TEST_NOW=4102444800;; after) export TEST_NOW=4102444801;; clock) export TEST_NOW=unknown;; esac
    check 37
    [[ ! -e results ]]
done
export CI_PERF_DISABLED=0 TEST_NOW=1793700000
printf 'false\nprintf "must not execute\\n"\n' > command.sh
set +e
bash "$helper" command.sh > actual.out 2> actual.err
actual=$?
set -e
[[ $actual == 1 && ! -s actual.out && ! -s actual.err ]]
printf 'printf "stdout\\n"\nprintf "stderr\\n" >&2\n' > command.sh
check 0
printf 'kill -TERM $$\n' > command.sh
export CI_PERF_ROOT="$tmp/signal-results"
set +e
bash "$helper" command.sh > actual.out 2> actual.err
actual=$?
set -e
[[ $actual == 143 && ! -s actual.out && ! -s actual.err ]]
grep -qx 'exit=143' "$CI_PERF_ROOT"/step.????????
export CI_PERF_ROOT="$tmp/cancel-results"
mkfifo cancel-gate
printf 'printf "%%s %%s\\n" "$$" "$(ps -o pgid= -p $$)" > ready\nread -r value < cancel-gate\nprintf "unreachable\\n"\n' > cancel.sh
setsid bash "$helper" cancel.sh > actual.out 2> actual.err &
cancel_process=$!
for attempt in $(seq 1 100); do
    [[ ! -s ready ]] || break
    sleep 0.05
done
[[ -s ready ]]
read -r cancel_child cancel_group < ready
[[ $cancel_group != "$(ps -o pgid= -p $$ | tr -d ' ')" ]]
kill -TERM -- "-$cancel_group"
set +e
wait "$cancel_process"
actual=$?
set -e
[[ $actual == 143 && ! -s actual.out && ! -s actual.err ]]
state=$(ps -o stat= -p "$cancel_child" || true)
[[ -z $state || $state == Z* ]]
! grep -q '^exit=0$' "$CI_PERF_ROOT"/step.????????
cancel_group=''
for manifest in "$tmp"/*/step.????????.collectors; do
    [[ -f $manifest ]] || continue
    while read -r pid; do
        [[ -n $pid ]] || continue
        state=$(ps -o stat= -p "$pid" || true)
        [[ -z $state || $state == Z* ]]
    done < "$manifest"
done
echo 'PASS: exact stdout/stderr, exits 0/1/37/143, errexit, start/inside/disabled/before/end/after'
