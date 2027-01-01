#!/usr/bin/env bash
set -euo pipefail

CDPATH='' cd -P "$(dirname "$0")/.."

check_snapshot() {
  dotnet test src/Trulic.Compiler.Tests -c Release \
    --filter FullyQualifiedName=Trulic.Compiler.Tests.CodeGen.BootstrapSnapshotTests.CheckedInSnapshot_MatchesEmissionOfCompilerModules \
    -- RunConfiguration.TreatNoTestsAsError=true
}

# A policy can change how the compiler emits its own snapshot. Generate
# once with the old policies, once with the new ones, then check for drift.
UPDATE_GOLDENS=1 check_snapshot
UPDATE_GOLDENS=1 check_snapshot
UPDATE_GOLDENS=0 check_snapshot

# The CLI build loads the compiler we just replaced as a Roslyn analyzer.
dotnet run --project src/Trulic.Cli -c Release --disable-build-servers -- compile --update-baseline
dotnet run --project src/Trulic.Cli -c Release --no-build -- compile
