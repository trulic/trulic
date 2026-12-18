#!/usr/bin/env bash
set -euo pipefail

suite=$1
shift
if [[ $suite == Trulic.Verification.Tests ]]; then
  set -- --settings "src/$suite/$suite.runsettings" "$@"
fi

dotnet test "src/$suite/bin/Release/net11.0/$suite.dll" "$@" -- RunConfiguration.TreatNoTestsAsError=true
