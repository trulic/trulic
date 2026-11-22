#!/usr/bin/env bash
# #1474 after #1476 (pinned to a1c9ae23d): same-binary A/B of the mutation key
# path on the root system. Not shipped code; requires post-1476/prototype.patch
# applied and Trulic.Cli built in Release.
#
# Modes:
#   main  -> BaselineHashState path (TRULIC_SPIKE_KEY unset)
#   lazy  -> seeded walk prototype (TRULIC_SPIKE_KEY=lazy)
#   check -> computes both and throws on any key mismatch (TRULIC_SPIKE_KEY=check)
#
# Environment / argument overrides:
#   REPO  repository root (default: git rev-parse --show-toplevel)
#   CLI   path to Release trulic.dll (default: $REPO/src/Trulic.Cli/bin/Release/net10.0/trulic.dll)
#   OUT   output directory (default: $1 or $REPO/.tmp/post-1476-pairs)
set -u

REPO="${REPO:-$(git rev-parse --show-toplevel)}"
CLI="${CLI:-$REPO/src/Trulic.Cli/bin/Release/net10.0/trulic.dll}"
OUT="${OUT:-${1:-$REPO/.tmp/post-1476-pairs}}"

mkdir -p "$OUT"
cd "$REPO" || exit 1

reset_inputs() {
  git checkout -q -- mutation-baseline.json docs/generated 2>/dev/null
  git clean -fdq docs/generated 2>/dev/null
}

read_load() {
  if command -v powershell >/dev/null 2>&1; then
    powershell -NoProfile -Command "(Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average" 2>/dev/null | tr -d '\r'
  elif [ -r /proc/loadavg ]; then
    awk '{print $1}' /proc/loadavg
  else
    echo "n/a"
  fi
}

run() { # label mode cold|warm
  local label=$1 mode=$2 kind=$3
  reset_inputs
  [ "$kind" = cold ] && rm -rf .trulic
  local s
  s=$(date +%s.%N)
  if [ "$mode" = main ]; then
    env -u TRULIC_SPIKE_KEY dotnet "$CLI" compile --update-baseline --verbose > "$OUT/$label.txt" 2>&1
  else
    TRULIC_SPIKE_KEY=$mode dotnet "$CLI" compile --update-baseline --verbose > "$OUT/$label.txt" 2>&1
  fi
  local rc=$? e
  e=$(date +%s.%N)
  local phases
  phases=$(grep -a "Mutation phases" "$OUT/$label.txt" | tail -1)
  local load
  load=$(read_load)
  printf '%s\t%s\t%s\trc=%s\twall=%.1f\tload=%s\t%s\n' \
    "$label" "$mode" "$kind" "$rc" "$(awk -v a="$s" -v b="$e" 'BEGIN{print b-a}')" "$load" "$phases" \
    | tee -a "$OUT/results.tsv"
  cp .trulic/mutation-results.json "$OUT/$label.mutation-results.json" 2>/dev/null
}

run check-cold check cold
run p1-A-cold main cold;  run p1-B-cold lazy cold
run p2-B-cold lazy cold;  run p2-A-cold main cold
run p3-A-cold main cold;  run p3-B-cold lazy cold
run w1-A-warm main warm;  run w1-B-warm lazy warm
run w2-B-warm lazy warm;  run w2-A-warm main warm
run w3-A-warm main warm;  run w3-B-warm lazy warm
reset_inputs
echo done > "$OUT/done"
