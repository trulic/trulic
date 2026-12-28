#!/usr/bin/env bash
# Compare the generated docs and the mutation baselines with the commit.
# docs.json names the version of the build, which changes with each commit, and a page names a release. Those lines are no
# difference, and neither is the digest of a page: the page itself shows a change.
set -euo pipefail

paths=(docs/generated ':(glob)**/mutation-baseline.json')
git add --intent-to-add -- "${paths[@]}"
git diff --exit-code -I 'toolchain (`|<code>)[^`<]+(`|</code>)\.' -I '^ *"(toolchain|sha256)": "' -- "${paths[@]}"
