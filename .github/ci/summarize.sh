#!/usr/bin/env bash
[[ ${CI_PERF_DISABLED:-0} != 1 ]] || exit 0
root=artifacts/ci-performance-telemetry
[[ -d $root ]] || exit 0
dotnet run --project eng/ci-telemetry/Summary.csproj -c Release -- "$root" || echo 'Telemetry summary unavailable; raw evidence retained'
# Preserve summaries and small records first. Record every omitted large file.
total=0
while IFS= read -r -d '' file; do
    bytes=$(stat -c %s "$file")
    if (( total + bytes > 133169152 )); then
        printf '%s\t%s\n' "$bytes" "${file#"$root/"}" >> "$root/omitted.tsv"
        rm -f -- "$file"
    else
        total=$((total + bytes))
    fi
done < <(find "$root" -type f ! -name omitted.tsv -printf '%s %p\0' | sort -zn | cut -z -d' ' -f2-)
exit 0
