#!/usr/bin/env bash
set -euo pipefail

suite=$1
shift

shard=""
if [[ ${1:-} == --shard ]]; then
  shard=$2
  shift 2
fi

dll="src/$suite/bin/Release/net11.0/$suite.dll"
extra=()
if [[ $suite == Trulic.Verification.Tests ]]; then
  extra+=(--settings "src/$suite/$suite.runsettings")
fi
if [[ -n $shard ]]; then
  filter=$(python3 .github/ci/shard-tests.py "$dll" "$shard")
  extra+=(--filter "$filter")
fi

dotnet test "$dll" ${extra[@]+"${extra[@]}"} "$@" -- RunConfiguration.TreatNoTestsAsError=true
