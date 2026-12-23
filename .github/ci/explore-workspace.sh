#!/usr/bin/env bash
set -euo pipefail

# Exploration writes its own guide and replay files. Keep the ordinary build's artifacts intact.
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT
git archive HEAD | tar -xf - -C "$workspace"
cd "$workspace"
"$TRULIC_CLI" compile --explore --explore-budget "$1" --explore-seed "$2" --explore-engines both --explore-claims on | tee run.log
if ! grep -Eq '^Exploration: [1-9][0-9]*/' run.log; then
  echo '::error::Workspace exploration did not try any inputs.'
  exit 1
fi
