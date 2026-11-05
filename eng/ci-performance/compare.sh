#!/usr/bin/env bash
set -euo pipefail
source=$(realpath "$(dirname "$0")/compare.cs")
dotnet build "$source" -c Release -p:UseSharedCompilation=false >&2
exec dotnet run "$source" --no-build -c Release -- "$@"
