#!/usr/bin/env bash
set -euo pipefail

extension_line() {
  local major=$1 minor=$2 previous
  if (( minor > 0 )); then
    echo "$major.$((minor - 1))"
  else
    # The last minor of the previous major depends on which releases shipped (ADR-0089).
    previous=$(git describe --first-parent --tags --abbrev=0 --match "v$((major - 1)).[0-9]*")
    [[ "$previous" =~ ^v([0-9]+\.[0-9]+)\.[0-9]+ ]] || return 1
    echo "${BASH_REMATCH[1]}"
  fi
}

if [[ "$GITHUB_REF_TYPE" == tag ]]; then
  version=${GITHUB_REF_NAME#v}
  if [[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.0-preview\.([1-9][0-9]{0,3})$ && "$version" != 0.0.* ]]; then
    line=$(extension_line "${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}")
    vsix="$line.$((50000 + BASH_REMATCH[3]))"
  elif [[ "$version" =~ ^[0-9]+\.[0-9]+\.(0|[1-9][0-9]{0,3})$ ]]; then
    vsix=$version
  else
    echo "::error::Use a stable tag or a preview tag such as v0.5.0-preview.1."
    exit 1
  fi
else
  base=$(dotnet msbuild src/Trulic.Cli/Trulic.Cli.csproj -t:MinVer -getProperty:MinVerVersion)
  if [[ "$base" =~ ^([0-9]+)\.([0-9]+)\.0- && "$base" != 0.0.* ]]; then
    major=${BASH_REMATCH[1]}
    minor=${BASH_REMATCH[2]}
  elif [[ "$base" =~ ^([0-9]+)\.([0-9]+)\.[0-9]+$ ]]; then
    # A stable tag can land on the selected commit before the nightly starts.
    major=${BASH_REMATCH[1]}
    minor=$((BASH_REMATCH[2] + 1))
  else
    echo "::error::Cannot derive the next release from $base."
    exit 1
  fi
  version="$major.$minor.0-nightly.$(date -u +%Y%m%d).$GITHUB_RUN_NUMBER"
  line=$(extension_line "$major" "$minor")
  vsix="$line.$((10000 + GITHUB_RUN_NUMBER))"
  echo "MinVerVersionOverride=$version" >> "$GITHUB_ENV"
fi
echo "RELEASE_VERSION=$version" >> "$GITHUB_ENV"
echo "VSIX_VERSION=$vsix" >> "$GITHUB_ENV"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  echo "release_version=$version" >> "$GITHUB_OUTPUT"
fi
