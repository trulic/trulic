#!/usr/bin/env bash
[[ ${CI_PERF_DISABLED:-0} != 1 ]] || exit 0
root=artifacts/ci-performance-telemetry
[[ -d $root ]] || exit 0
repo=$(cd "$(dirname "$0")/../.." && pwd)
GITHUB_STEP_SUMMARY='' dotnet run --project "$repo/eng/ci-telemetry/Summary.csproj" -c Release -- "$root" || echo 'Telemetry summary unavailable; raw evidence retained'
# Preserve summaries and small records first. Record every omitted large file.
total=0
while IFS= read -r -d '' file; do
    bytes=$(stat -c %s "$file")
    if (( total + bytes > 133169152 )); then
        if rm -f -- "$file"; then
            printf '%s\t%s\n' "$bytes" "${file#"$root/"}" >> "$root/omitted.tsv"
        fi
    else
        total=$((total + bytes))
    fi
done < <(find "$root" -type f ! -path "$root/omitted.tsv" ! -path "$root/summary.md" ! -path "$root/summary.json" -printf '%s %p\0' | sort -zn | cut -z -d' ' -f2-)
dotnet run --project "$repo/eng/ci-telemetry/Summary.csproj" -c Release -- --finalize "$root" || echo 'Telemetry retention summary unavailable'
exit 0
