#!/usr/bin/env bash
# Compare the generated docs and the mutation baselines with the commit.
# The commit holds the docs of a development build, and a release states its own version. That line is no difference, and
# neither is the digest of a page: the page itself shows a change.
set -euo pipefail

paths=(docs/generated ':(glob)**/mutation-baseline.json')
git add --intent-to-add -- "${paths[@]}"
git diff --exit-code -I 'toolchain (`|<code>)[^`<]+(`|</code>)\.' -I '^ *"(toolchain|sha256)": "' -- "${paths[@]}"
