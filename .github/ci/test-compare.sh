#!/usr/bin/env bash
set -euo pipefail
mkdir -p artifacts/ci-performance-telemetry
tmp=$(mktemp -d artifacts/ci-performance-telemetry/compare.XXXXXXXX)
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/a" "$tmp/b"
cat > "$tmp/a/tests.trx" <<'EOF'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions><UnitTest id="1"><TestMethod className="Example" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" testName="one" outcome="Passed" duration="00:00:01.5000000" /></Results><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" notExecuted="0" /></ResultSummary></TestRun>
EOF
cp "$tmp/a/tests.trx" "$tmp/b/tests.trx"
dotnet run eng/ci-performance/compare.cs -- "$tmp/a" "$tmp/b" > "$tmp/actual"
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
    if dotnet run eng/ci-performance/compare.cs -- "$tmp/a" "$tmp/b" > "$tmp/rejected" 2>&1; then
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
    dotnet run eng/ci-performance/compare.cs -- "$tmp/a" "$tmp/b" > "$tmp/actual"
    tr -d '\r' < "$tmp/actual" > "$tmp/normalized"
    sed "s/\"Outcome\":\"Passed\"/\"Outcome\":\"$outcome\"/g" "$tmp/expected" > "$tmp/mapped"
    cmp "$tmp/mapped" "$tmp/normalized"
done
cp "$tmp/passed.trx" "$tmp/a/tests.trx"
for counter in error timeout aborted inconclusive passedButRunAborted notRunnable disconnected warning completed inProgress pending; do
    sed "s/total=\"1\"/$counter=\"0\" total=\"1\"/" "$tmp/passed.trx" > "$tmp/b/tests.trx"
    dotnet run eng/ci-performance/compare.cs -- "$tmp/a" "$tmp/b" > "$tmp/actual"
    tr -d '\r' < "$tmp/actual" > "$tmp/normalized"
    cmp "$tmp/expected" "$tmp/normalized"
    sed -i "s/$counter=\"0\"/$counter=\"1\"/" "$tmp/b/tests.trx"
    if dotnet run eng/ci-performance/compare.cs -- "$tmp/a" "$tmp/b" > "$tmp/rejected" 2>&1; then
        echo "Incorrectly accepted nonzero $counter" >&2
        exit 1
    fi
done
echo 'PASS: whole JSON, population, completion and counter consistency'
