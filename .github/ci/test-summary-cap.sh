#!/usr/bin/env bash
set -euo pipefail
helper=$(realpath "$(dirname "$0")/summarize.sh")
repo=$(cd "$(dirname "$helper")/../.." && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cd "$tmp"
# A dotnet that fails every call: this checks the fallback, not a summary. test-summary.ps1 owns the successful run.
mkdir bin
cat > bin/dotnet <<SHIM
#!/usr/bin/env bash
printf '%s|%s|%s\n' "\$PWD" "\${GITHUB_STEP_SUMMARY-unset}" "\$*" >> '$tmp/calls'
exit 1
SHIM
chmod +x bin/dotnet
mkdir -p artifacts/ci-performance-telemetry
printf 'retained\n' > artifacts/ci-performance-telemetry/summary.md
truncate -s 134217729 artifacts/ci-performance-telemetry/huge.payload
status=0
PATH="$tmp/bin:$PATH" GITHUB_STEP_SUMMARY='job summary.md' bash "$helper" > out 2> err || status=$?
(( status == 0 ))
printf '%s\n' 'Telemetry summary unavailable; raw evidence retained' 'Telemetry retention summary unavailable' > expected
cmp expected out
[[ ! -s err ]]
project="$repo/eng/ci-telemetry/Summary.csproj"
input="$tmp/artifacts/ci-performance-telemetry"
printf '%s\n' "$repo||run --project $project -c Release -- $input" "$repo|$tmp/job summary.md|run --project $project -c Release -- --finalize $input" > expected
cmp expected calls
printf 'retained\n' | cmp - artifacts/ci-performance-telemetry/summary.md
[[ ! -e 'job summary.md' && ! -e artifacts/ci-performance-telemetry/summary.json ]]
[[ ! -e artifacts/ci-performance-telemetry/huge.payload ]]
printf '134217729\thuge.payload\n' > expected
cmp expected artifacts/ci-performance-telemetry/omitted.tsv
echo 'PASS: failing dotnet at both calls from the repository: exact fallback messages, preseeded summary unchanged, zero exit, oversized input omitted, exact omission ledger'
