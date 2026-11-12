#!/usr/bin/env bash
[[ ${CI_PERF_DISABLED:-0} != 1 ]] || exit 0
root=artifacts/ci-performance-telemetry
[[ -d $root ]] || exit 0
repo=$(cd "$(dirname "$0")/../.." && pwd)
# Run Summary from the repository so its global.json picks the SDK; the caller's directory may pin another or none.
input=$PWD/$root
(cd "$repo" && GITHUB_STEP_SUMMARY='' dotnet run --project "$repo/eng/ci-telemetry/Summary.csproj" -c Release -- "$input") || echo 'Telemetry summary unavailable; raw evidence retained'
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
# A relative job summary names a file under the caller's directory.
case ${GITHUB_STEP_SUMMARY-} in
    '' | /* | \\* | [A-Za-z]:[\\/]*) ;;
    *) GITHUB_STEP_SUMMARY=$PWD/$GITHUB_STEP_SUMMARY ;;
esac
(cd "$repo" && dotnet run --project "$repo/eng/ci-telemetry/Summary.csproj" -c Release -- --finalize "$input") || echo 'Telemetry retention summary unavailable'
exit 0
