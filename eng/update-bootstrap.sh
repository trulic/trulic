#!/usr/bin/env bash
set -euo pipefail

CDPATH='' cd -P "$(dirname "$0")/.."

check_snapshot() {
  dotnet test src/Trulic.Compiler.Tests -c Release \
    --filter FullyQualifiedName=Trulic.Compiler.Tests.CodeGen.BootstrapSnapshotTests.CheckedInSnapshot_MatchesEmissionOfCompilerModules \
    -- RunConfiguration.TreatNoTestsAsError=true
}

# The compiler built from the new snapshot must emit the same files.
UPDATE_GOLDENS=1 check_snapshot
UPDATE_GOLDENS=0 check_snapshot

dotnet run --project src/Trulic.Cli -c Release -- compile --update-baseline
dotnet run --project src/Trulic.Cli -c Release --no-build -- compile
