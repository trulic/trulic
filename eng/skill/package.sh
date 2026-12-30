#!/usr/bin/env bash
set -euo pipefail

usage="usage: package.sh <version> <output-dir>"
version="${1:?$usage}"
out="${2:?$usage}"
root="$(cd "$(dirname "$0")/../.." && pwd)"

mkdir -p "$out"
archive="$(cd "$out" && pwd)/trulic-skill-v$version.zip"
rm -f "$archive"
(cd "$root/skills" && zip -qX "$archive" trulic/SKILL.md)
echo "$archive"
