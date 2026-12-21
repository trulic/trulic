#!/usr/bin/env bash
# Packs the adopter skill of one release as trulic-skill-v<version>.zip. The
# archive holds trulic/SKILL.md, stamped with the version and linked to the
# documentation at the release tag or nightly commit.
set -euo pipefail

usage="usage: package.sh <version> <output-dir> [source-ref]"
version="${1:?$usage}"
out="${2:?$usage}"
root="$(cd "$(dirname "$0")/../.." && pwd)"
ref="${3:-v$version}"
placeholder='  trulic-version: "0.0.0"'
stamp="  trulic-version: \"$version\""

if [ "$(grep -cxF "$placeholder" "$root/skills/trulic/SKILL.md")" != 1 ]; then
  echo "skills/trulic/SKILL.md must hold the line '$placeholder' once" >&2
  exit 1
fi

stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
mkdir "$stage/trulic"
sed -e "s|^$placeholder\$|$stamp|" \
    -e "s|github\.com/trulic/trulic/blob/main/|github.com/trulic/trulic/blob/$ref/|g" \
    "$root/skills/trulic/SKILL.md" > "$stage/trulic/SKILL.md"

mkdir -p "$out"
archive="$(cd "$out" && pwd)/trulic-skill-v$version.zip"
rm -f "$archive"
(cd "$stage" && zip -qrX "$archive" trulic)
echo "$archive"
