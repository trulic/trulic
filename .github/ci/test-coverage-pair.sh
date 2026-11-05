#!/usr/bin/env bash
set -euo pipefail
repo=$(cd "$(dirname "$0")/../.." && pwd)
helper="$repo/.github/ci/coverage-pair.sh"
export SUMMARY_DLL=${1:-$repo/eng/ci-telemetry/bin/Release/net10.0/Summary.dll}
export REAL_DOTNET=$(command -v dotnet)
fixture="$repo/.github/ci/fixtures/diagnostic-pair.xml"
wrong="$repo/.github/ci/fixtures/diagnostic-wrong-pair.xml"
# These independent failures also reproduce the original comparator defect.
if "$REAL_DOTNET" "$SUMMARY_DLL" --compare "$wrong" "$wrong" 0 0 >/dev/null 2>&1; then echo 'Accepted unrelated identities'; exit 1; fi
if "$REAL_DOTNET" "$SUMMARY_DLL" --compare "$fixture" "$fixture" 124 0 >/dev/null 2>&1; then echo 'Accepted failed command'; exit 1; fi
temporary=$(realpath "${TMPDIR:-/tmp}")
tmp=$(mktemp -d "$temporary/ci-telemetry.XXXXXXXX")
[[ $(realpath "$tmp") == "$temporary"/ci-telemetry.* ]] || exit 1
trap 'rm -rf "$tmp"' EXIT
export PAIR_OFF_FIXTURE="$fixture" PAIR_ON_FIXTURE="$fixture" PAIR_OFF_EXIT=0 PAIR_ON_EXIT=0
mkdir -p "$tmp/fake"
cat > "$tmp/fake/date" <<'EOF'
#!/bin/bash
echo 1794000000
EOF
cat > "$tmp/fake/time" <<'EOF'
#!/bin/bash
[[ $1 == -o && $3 == -f && $4 == 'wall=%e user=%U system=%S' ]] || exit 88
printf 'fixture timing\n' > "$2"
shift 4
exec "$@"
EOF
cat > "$tmp/fake/timeout" <<'EOF'
#!/bin/bash
[[ $1 == -k && $2 == 5s && $3 == 90s ]] || exit 89
shift 3
exec "$@"
EOF
cat > "$tmp/fake/dotnet" <<'EOF'
#!/bin/bash
if [[ $1 == run ]]; then
    while [[ $1 != -- ]]; do shift; done
    shift
    exec "$REAL_DOTNET" "$SUMMARY_DLL" "$@"
fi
[[ $1 == test ]] || exit 90
while [[ $1 != --filter ]]; do shift; done
[[ $2 == 'FullyQualifiedName=Trulic.Compiler.Tests.E2E.CodeGenCompilationTests.TypeAlias_Simple_Compiles|FullyQualifiedName=Trulic.Compiler.Tests.E2E.CodeGenCompilationTests.ShapeFieldNamedCompareTo_Compiles' ]] || exit 91
mkdir -p artifacts/ci-performance-telemetry/pair/off
[[ $PAIR_OFF_FIXTURE == missing ]] || cp "$PAIR_OFF_FIXTURE" artifacts/ci-performance-telemetry/pair/off/report.trx
exit "$PAIR_OFF_EXIT"
EOF
cat > "$tmp/fake/dotnet-coverage" <<'EOF'
#!/bin/bash
[[ $1 == collect && $6 == *'--filter "FullyQualifiedName=Trulic.Compiler.Tests.E2E.CodeGenCompilationTests.TypeAlias_Simple_Compiles|FullyQualifiedName=Trulic.Compiler.Tests.E2E.CodeGenCompilationTests.ShapeFieldNamedCompareTo_Compiles"'* ]] || exit 92
mkdir -p artifacts/ci-performance-telemetry/pair/on
[[ $PAIR_ON_FIXTURE == missing ]] || cp "$PAIR_ON_FIXTURE" artifacts/ci-performance-telemetry/pair/on/report.trx
exit "$PAIR_ON_EXIT"
EOF
chmod +x "$tmp/fake/"*
export PATH="$tmp/fake:$PATH" CI_PERF_DISABLED=0 GITHUB_RUN_ID=1
sed 's/ShapeFieldNamedCompareTo_Compiles/TypeAlias_Simple_Compiles/g' "$fixture" > "$tmp/duplicate.trx"
sed "s/passed='2'/passed='3'/" "$fixture" > "$tmp/drift.trx"
for scenario in valid wrong duplicate off-failure on-timeout missing drift failed-report; do
    mkdir "$tmp/$scenario"
    cd "$tmp/$scenario"
    export PAIR_OFF_FIXTURE="$fixture" PAIR_ON_FIXTURE="$fixture" PAIR_OFF_EXIT=0 PAIR_ON_EXIT=0
    case $scenario in
        wrong) export PAIR_OFF_FIXTURE="$wrong" PAIR_ON_FIXTURE="$wrong";;
        duplicate) export PAIR_OFF_FIXTURE="$tmp/duplicate.trx" PAIR_ON_FIXTURE="$tmp/duplicate.trx";;
        off-failure) export PAIR_OFF_EXIT=1;;
        on-timeout) export PAIR_ON_EXIT=124;;
        missing) export PAIR_ON_FIXTURE=missing;;
        drift) export PAIR_ON_FIXTURE="$tmp/drift.trx";;
        failed-report) export PAIR_ON_FIXTURE="$repo/.github/ci/fixtures/diagnostic-failed-pair.xml";;
    esac
    bash "$helper"
    result=artifacts/ci-performance-telemetry/pair/validation.txt
    if [[ $scenario == valid ]]; then
        printf 'Validated diagnostic pair: 2 identical identities/outcomes; no full-suite inference\ncomparison_exit=0\n' > expected
        tr -d '\r' < "$result" > normalized
        cmp expected normalized
    else
        grep -q '^comparison=invalid ' "$result"
        ! grep -q '^Validated diagnostic pair:' "$result"
    fi
    grep -q "^exit=$PAIR_OFF_EXIT " artifacts/ci-performance-telemetry/pair/off.time
    grep -q "^exit=$PAIR_ON_EXIT " artifacts/ci-performance-telemetry/pair/on.time
done
echo 'PASS: actual pair shell, exact identities/multiplicity, immediate exits, missing reports and counter drift; all experiments remain non-gating'
