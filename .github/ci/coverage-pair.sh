#!/usr/bin/env bash
# A diagnostic pair never replaces the required covered suite.
set -u
bash "$(dirname "$0")/deep-active.sh" || exit 0
root=artifacts/ci-performance-telemetry/pair
mkdir -p "$root" || exit 0
filter='FullyQualifiedName=Trulic.Compiler.Tests.E2E.CodeGenCompilationTests.TypeAlias_Simple_Compiles|FullyQualifiedName=Trulic.Compiler.Tests.E2E.CodeGenCompilationTests.ShapeFieldNamedCompareTo_Compiles'
declare -A statuses=()
order=(off on)
[[ ${GITHUB_RUN_ID:-0} =~ ^[0-9]+$ ]] && (( ${GITHUB_RUN_ID:-0} % 2 == 0 )) && order=(on off)
unset CI_PERF_HELPER_ROOT
for mode in "${order[@]}"; do
    # The filter is one argument, including its | separator.
    args=(dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --filter "$filter" --logger trx --results-directory "$root/$mode")
    if [[ $mode == on ]]; then
        args=(dotnet-coverage collect -f cobertura -o "$root/diagnostic.xml" "dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --filter \"$filter\" --logger trx --results-directory $root/$mode")
    fi
    env time -o "$root/$mode.time" -f 'wall=%e user=%U system=%S' timeout -k 5s 90s "${args[@]}"
    statuses[$mode]=$?
    echo "exit=${statuses[$mode]} order=${order[*]} scope=two-compilation-tests" >> "$root/$mode.time"
done
mapfile -t off < <(find "$root/off" -name '*.trx')
mapfile -t on < <(find "$root/on" -name '*.trx')
if [[ ${#off[@]} == 1 && ${#on[@]} == 1 ]]; then
    dotnet run --project eng/ci-telemetry/Summary.csproj -c Release -- --compare "${off[0]}" "${on[0]}" "${statuses[off]}" "${statuses[on]}" > "$root/validation.txt" 2>&1
    comparison=$?
    echo "comparison_exit=$comparison" >> "$root/validation.txt"
    [[ $comparison == 0 ]] || echo 'comparison=invalid (command status, population or report)' >> "$root/validation.txt"
else
    echo 'comparison=invalid (missing or multiple TRX)' > "$root/validation.txt"
fi
exit 0
