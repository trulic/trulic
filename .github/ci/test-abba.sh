#!/usr/bin/env bash
set -euo pipefail
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/harness"
cp eng/ci-performance/{abba.sh,compare.sh,compare.cs} "$tmp/harness/"
# Resource discovery has its own real-reader contracts; these workloads need no CPU quota.
printf 'exit 0\n' > "$tmp/harness/check-resources.sh"
cat > "$tmp/fixture.trx" <<'EOF'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions><UnitTest id="1"><TestMethod className="Example" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" testName="one" outcome="Passed" duration="00:00:01.5000000" /></Results><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" notExecuted="0" /></ResultSummary></TestRun>
EOF
export FIXTURE="$tmp/fixture.trx" ORDER="$tmp/order" TRULIC_GRIDS=sampled
cat > "$tmp/a.sh" <<'EOF'
echo A >> "$ORDER"
cp "$FIXTURE" "$CI_PERF_RESULTS/tests.trx"
EOF
cat > "$tmp/b.sh" <<'EOF'
echo B >> "$ORDER"
[[ ${FAIL_WORKLOAD:-0} != 1 ]] || exit 37
cp "$FIXTURE" "$CI_PERF_RESULTS/tests.trx"
if [[ ${DRIFT:-0} == 1 ]]; then
    sed -i 's/testName="one"/testName="two"/' "$CI_PERF_RESULTS/tests.trx"
fi
EOF
export FAIL_WORKLOAD=0 DRIFT=0
git init -q "$tmp"
git -C "$tmp" -c user.name=Fixture -c user.email=fixture@example.invalid commit -q --allow-empty -m fixture
cd "$tmp"
bash "$tmp/harness/abba.sh" "$tmp/a.sh" "$tmp/b.sh" "$tmp/success" > "$tmp/log" 2>&1
printf 'A\nB\nB\nA\n' > "$tmp/expected-order"
cmp "$tmp/expected-order" "$ORDER"
find "$tmp/success" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' | LC_ALL=C sort > "$tmp/dirs"
printf 'baseline-1\nbaseline-2\ncandidate-1\ncandidate-2\n' > "$tmp/expected-dirs"
cmp "$tmp/expected-dirs" "$tmp/dirs"
printf '%s\n' '{"Baseline":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}],"Candidate":[{"TestId":"1","Identity":"Example:one","Outcome":"Passed","Seconds":1.5}]}' > "$tmp/expected-json"
for run in candidate-1 candidate-2 baseline-2; do
    tr -d '\r' < "$tmp/success/$run/population.json" > "$tmp/json"
    cmp "$tmp/expected-json" "$tmp/json"
done
: > "$ORDER"
export FAIL_WORKLOAD=1
set +e
bash "$tmp/harness/abba.sh" "$tmp/a.sh" "$tmp/b.sh" "$tmp/failure" > "$tmp/log" 2>&1
status=$?
set -e
[[ $status == 37 ]]
printf 'A\nB\n' > "$tmp/expected-order"
cmp "$tmp/expected-order" "$ORDER"
find "$tmp/failure" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' | LC_ALL=C sort > "$tmp/dirs"
printf 'baseline-1\ncandidate-1\n' > "$tmp/expected-dirs"
cmp "$tmp/expected-dirs" "$tmp/dirs"
[[ -z $(find "$tmp/failure" -name population.json) ]]
export FAIL_WORKLOAD=0 DRIFT=1
if bash "$tmp/harness/abba.sh" "$tmp/a.sh" "$tmp/b.sh" "$tmp/drift" > "$tmp/log" 2>&1; then
    echo 'Accepted population drift' >&2
    exit 1
fi
grep -q 'Executed test populations or outcomes differ' "$tmp/log"
printf 'exit 23\n' > "$tmp/harness/check-resources.sh"
: > "$ORDER"
set +e
bash "$tmp/harness/abba.sh" "$tmp/a.sh" "$tmp/b.sh" "$tmp/resources" > "$tmp/log" 2>&1
status=$?
set -e
[[ $status == 23 && ! -s $ORDER && ! -e $tmp/resources ]]
echo 'PASS: exact ABBA order, four directories, three comparisons, failure stop, drift and resource refusal'
