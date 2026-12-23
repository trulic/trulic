#!/usr/bin/env bash
set -euo pipefail

project=$(mktemp -d)
trap 'rm -rf "$project"' EXIT
cp examples/{MutationStrengthened,Shared,WeightedSettlement}.trulic "$project/"
echo '{"formatting":{"indentStyle":"Spaces2"}}' > "$project/trulic.json"
cd "$project"
"$TRULIC_CLI" compile --explore-budget "$1" --explore-seed "$2" --explore-engines both -v | tee run.log
grep -Fqx "Exploration: $1/$1 inputs, seed $2, engines both, 0 failures." run.log
if grep -E '^Explore .*(: (Incomplete|Unavailable)|, [1-9][0-9]* lost|no admitted assertion)' run.log; then
  echo '::error::The control project has a gap in its exploration.'
  exit 1
fi
