#!/usr/bin/env bash
set -euo pipefail
mkdir -p artifacts/ci-performance-telemetry
tmp=$(mktemp -d artifacts/ci-performance-telemetry/compare.XXXXXXXX)
trap 'rm -rf "$tmp"' EXIT

compare() { bash eng/ci-performance/compare.sh "$@"; }

mkdir "$tmp/fake"
cat > "$tmp/fake/dotnet" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
[[ " $* " == *' -c Release '* ]] || exit 63
case $1 in
    build)
        echo build >> "$COMPARE_ORDER"
        printf 'NU1903 fixture audit warning\n'
        printf 'build diagnostics\n' >&2
        exit "${COMPARE_BUILD_EXIT:-0}"
        ;;
    run)
        echo run >> "$COMPARE_ORDER"
        if [[ ${COMPARE_CACHE:-cold} == cold && " $* " != *' --no-build '* ]]; then
            printf 'NU1903 fixture audit warning\n'
        fi
        printf '%s\n' '{"Baseline":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}],"Candidate":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}]}'
        exit "${COMPARE_RUN_EXIT:-0}"
        ;;
    *) exit 64 ;;
esac
EOF
chmod +x "$tmp/fake/dotnet"
printf '%s\n' '{"Baseline":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}],"Candidate":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}]}' > "$tmp/channel-expected"
for cache in warm cold; do
    export COMPARE_CACHE=$cache COMPARE_ORDER="$tmp/$cache-order" COMPARE_BUILD_EXIT=0 COMPARE_RUN_EXIT=0
    PATH="$tmp/fake:$PATH" compare first second > "$tmp/$cache-json" 2> "$tmp/$cache-diagnostics"
    tr -d '\r' < "$tmp/$cache-json" > "$tmp/channel-normalized"
    if ! cmp "$tmp/channel-expected" "$tmp/channel-normalized"; then
        cat "$tmp/$cache-json" >&2
        exit 1
    fi
done
printf 'build\nrun\n' > "$tmp/channel-order"
printf 'NU1903 fixture audit warning\nbuild diagnostics\n' > "$tmp/channel-diagnostics"
for cache in warm cold; do
    cmp "$tmp/channel-order" "$tmp/$cache-order"
    cmp "$tmp/channel-diagnostics" "$tmp/$cache-diagnostics"
    cat "$tmp/$cache-diagnostics" >&2
done
for phase in build run; do
    export COMPARE_CACHE=cold COMPARE_ORDER="$tmp/$phase-failure-order" COMPARE_BUILD_EXIT=0 COMPARE_RUN_EXIT=0
    case $phase in build) export COMPARE_BUILD_EXIT=37; expected_status=37;; run) export COMPARE_RUN_EXIT=41; expected_status=41;; esac
    if PATH="$tmp/fake:$PATH" compare first second > "$tmp/$phase-failure-json" 2> "$tmp/$phase-failure-diagnostics"; then
        status=0
    else
        status=$?
    fi
    [[ $status == "$expected_status" ]]
    if [[ $phase == build ]]; then
        [[ ! -s $tmp/$phase-failure-json ]]
        printf 'build\n' > "$tmp/failure-expected-order"
    else
        tr -d '\r' < "$tmp/$phase-failure-json" > "$tmp/channel-normalized"
        cmp "$tmp/channel-expected" "$tmp/channel-normalized"
        printf 'build\nrun\n' > "$tmp/failure-expected-order"
    fi
    cmp "$tmp/failure-expected-order" "$COMPARE_ORDER"
    cmp "$tmp/channel-diagnostics" "$tmp/$phase-failure-diagnostics"
    cat "$tmp/$phase-failure-diagnostics" >&2
done
unset COMPARE_CACHE COMPARE_ORDER COMPARE_BUILD_EXIT COMPARE_RUN_EXIT
mkdir "$tmp/a" "$tmp/b"
cat > "$tmp/a/tests.trx" <<'EOF'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions><UnitTest id="1"><TestMethod className="Example" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" testName="one" outcome="Passed" duration="00:00:01.5000000" /></Results><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" notExecuted="0" /></ResultSummary></TestRun>
EOF
cp "$tmp/a/tests.trx" "$tmp/b/tests.trx"
mkdir "$tmp/fresh-helper"
cp eng/ci-performance/{compare.sh,compare.cs} "$tmp/fresh-helper/"
for cache in cold warm; do
    bash "$tmp/fresh-helper/compare.sh" "$tmp/a" "$tmp/b" > "$tmp/fresh-$cache-json" 2> "$tmp/fresh-$cache-diagnostics"
    cat "$tmp/fresh-$cache-diagnostics" >&2
    tr -d '\r' < "$tmp/fresh-$cache-json" > "$tmp/channel-normalized"
    cmp "$tmp/channel-expected" "$tmp/channel-normalized"
done
compare "$tmp/a" "$tmp/b" > "$tmp/actual"
printf '%s\n' '{"Baseline":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}],"Candidate":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}]}' > "$tmp/expected"
# dotnet on Windows emits CRLF; the JSON characters are the contract.
tr -d '\r' < "$tmp/actual" > "$tmp/normalized"
cmp "$tmp/expected" "$tmp/normalized"
failures=0
for change in id identity outcome empty count counters executed aborted missing-status pending unknown-row skipped-count missing-counter other-counter; do
    cp "$tmp/a/tests.trx" "$tmp/b/tests.trx"
    case $change in
        id) sed -i -e 's/ id="1"/ id="2"/' -e 's/testId="1"/testId="2"/' "$tmp/b/tests.trx";;
        identity) sed -i 's/testName="one"/testName="two"/' "$tmp/b/tests.trx";;
        outcome) sed -i -e 's/outcome="Passed"/outcome="Failed"/' -e 's/outcome="Completed"/outcome="Failed"/' -e 's/passed="1"/passed="0"/' -e 's/failed="0"/failed="1"/' "$tmp/b/tests.trx";;
        empty) rm "$tmp/b/tests.trx";;
        count) sed -i 's/total="1"/total="2"/' "$tmp/b/tests.trx";;
        counters) sed -i -e 's/passed="1"/passed="0"/' -e 's/failed="0"/failed="1"/' "$tmp/b/tests.trx";;
        executed) sed -i 's/executed="1"/executed="0"/' "$tmp/b/tests.trx";;
        aborted) sed -i 's/outcome="Completed"/outcome="Aborted"/' "$tmp/b/tests.trx";;
        missing-status) sed -i 's/ outcome="Completed"//' "$tmp/b/tests.trx";;
        pending) sed -i 's/outcome="Completed"/outcome="InProgress"/' "$tmp/b/tests.trx";;
        unknown-row) sed -i 's/outcome="Passed"/outcome="Unknown"/' "$tmp/b/tests.trx";;
        skipped-count) sed -i 's/notExecuted="0"/notExecuted="1"/' "$tmp/b/tests.trx";;
        missing-counter) sed -i 's/ executed="1"//' "$tmp/b/tests.trx";;
        other-counter) sed -i 's/total="1"/aborted="1" total="1"/' "$tmp/b/tests.trx";;
    esac
    if compare "$tmp/a" "$tmp/b" > "$tmp/rejected" 2>&1; then
        echo "Incorrectly accepted $change" >&2
        failures=$((failures + 1))
    fi
done
[[ $failures == 0 ]] || exit 1
# Every supported row outcome has independent counters and a complete JSON pin.
cp "$tmp/a/tests.trx" "$tmp/passed.trx"
for outcome in Passed Failed NotExecuted; do
    cp "$tmp/passed.trx" "$tmp/a/tests.trx"
    case $outcome in
        Failed) sed -i -e 's/outcome="Passed"/outcome="Failed"/' -e 's/outcome="Completed"/outcome="Failed"/' -e 's/passed="1"/passed="0"/' -e 's/failed="0"/failed="1"/' "$tmp/a/tests.trx";;
        NotExecuted) sed -i -e 's/outcome="Passed"/outcome="NotExecuted"/' -e 's/executed="1"/executed="0"/' -e 's/passed="1"/passed="0"/' -e 's/notExecuted="0"/notExecuted="1"/' "$tmp/a/tests.trx";;
    esac
    cp "$tmp/a/tests.trx" "$tmp/b/tests.trx"
    compare "$tmp/a" "$tmp/b" > "$tmp/actual"
    tr -d '\r' < "$tmp/actual" > "$tmp/normalized"
    sed "s/\"Outcome\":\"Passed\"/\"Outcome\":\"$outcome\"/g" "$tmp/expected" > "$tmp/mapped"
    cmp "$tmp/mapped" "$tmp/normalized"
done
cp "$tmp/passed.trx" "$tmp/a/tests.trx"
for counter in error timeout aborted inconclusive passedButRunAborted notRunnable disconnected warning completed inProgress pending; do
    sed "s/total=\"1\"/$counter=\"0\" total=\"1\"/" "$tmp/passed.trx" > "$tmp/b/tests.trx"
    compare "$tmp/a" "$tmp/b" > "$tmp/actual"
    tr -d '\r' < "$tmp/actual" > "$tmp/normalized"
    cmp "$tmp/expected" "$tmp/normalized"
    sed -i "s/$counter=\"0\"/$counter=\"1\"/" "$tmp/b/tests.trx"
    if compare "$tmp/a" "$tmp/b" > "$tmp/rejected" 2>&1; then
        echo "Incorrectly accepted nonzero $counter" >&2
        exit 1
    fi
done
echo 'PASS: two cold/warm channel controls, two native failure exits and two fresh-helper executions'
echo 'PASS: whole JSON, population, completion and counter consistency'
