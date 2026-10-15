#!/bin/bash
# usage: e2erun.sh label [cachedir]
# One full E2E run (Release, prebuilt) with a TRX file, wall time and exit code.
# With a cache directory, the run uses the Roslyn-stage cache and the summary
# also records its hits and misses.
set -u
OUT=${SPIKE_OUT:-/tmp/spike-1201}; mkdir -p "$OUT"
L=$1
if [ -n "${2:-}" ]; then export TRULIC_CELL_CACHE=$2; else unset TRULIC_CELL_CACHE; fi
cd "$(git rev-parse --show-toplevel)"
s=$(date +%s.%N)
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release --no-build \
  --logger "trx;LogFileName=$OUT/$L.trx" > "$OUT/$L.log" 2>&1
rc=$?
echo "$L exit=$rc wall=$(echo "$(date +%s.%N)-$s" | bc) $(grep -E 'Passed!|Failed!' "$OUT/$L.log" | sed 's/ - Trulic.*//')" >> "$OUT/summary.txt"
if [ -n "${2:-}" ]; then
  cat "$2"/stats-*.txt 2>/dev/null | awk -F'[= ]' '{h+=$2; m+=$4} END {print "  cache hits="h" misses="m}' >> "$OUT/summary.txt"
  rm -f "$2"/stats-*.txt
fi
