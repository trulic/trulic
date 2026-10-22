#!/usr/bin/env bash
# Replaces the Mermaid that `trulic compile` inlines into docs/generated/index.html.
#
#   eng/update-mermaid.sh <version>     e.g. eng/update-mermaid.sh 11.17.2
#
# It fetches dist/mermaid.min.js of that npm release, writes it beside VERSION,
# and records the version and the sha256 of the bytes as fetched. Then:
#   1. build and run `MermaidScriptTests` (the hash check),
#   2. run `trulic compile` and commit docs/generated with the script, and
#   3. check THIRD-PARTY-NOTICES.md against the release's LICENSE.
set -euo pipefail

version="${1:?usage: eng/update-mermaid.sh <version>}"
root="$(cd "$(dirname "$0")/.." && pwd)"
target="$root/src/Trulic.Cli/Docs/Mermaid"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

(cd "$work" && npm pack "mermaid@$version" --silent > /dev/null)
tar -xzf "$work/mermaid-$version.tgz" -C "$work" package/dist/mermaid.min.js package/LICENSE

cp "$work/package/dist/mermaid.min.js" "$target/mermaid.min.js"
# sha256sum is GNU; macOS has shasum.
if command -v sha256sum >/dev/null; then
  sha="$(sha256sum "$target/mermaid.min.js" | cut -d' ' -f1)"
else
  sha="$(shasum -a 256 "$target/mermaid.min.js" | cut -d' ' -f1)"
fi
printf 'version=%s\nsha256=%s\n' "$version" "$sha" > "$target/VERSION"

echo "mermaid $version, sha256 $sha"
if ! diff -q <(sed -n '/^```text$/,/^```$/p' "$root/THIRD-PARTY-NOTICES.md" | sed '1d;$d') "$work/package/LICENSE" > /dev/null; then
  echo "The LICENSE of this release differs from THIRD-PARTY-NOTICES.md; update the notice." >&2
fi
