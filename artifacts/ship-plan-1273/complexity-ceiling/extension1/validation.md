# Native validation commands and binding

Inputs: staged merge of1c + immutable141 plus authorized CI1 adapter and exact c075 metadata correction. Runs occur before the merge commit; source-identity.json binds the final normalized source and exact native files. They are not relabelled 9f, 141, c075 or a prior approved head. Native Windows/.NET10 Release, normal analyzers, DOTNET_PROCESSOR_COUNT=4, TRULIC_GRIDS=sampled, -m:1 -nr:false -p:UseSharedCompilation=false and normal outputs. Tests use final-integration/native.runsettings (four xUnit threads, no-empty-host guard). Every .exit captures LASTEXITCODE immediately. native-counts.json matches full native TRX counters to each result's outcome; archives retain whole messages.

Common test invocation: dotnet test <project> -c Release -m:1 -nr:false -p:UseSharedCompilation=false --settings artifacts/ship-plan-1273/complexity-ceiling/final-integration/native.runsettings --filter <filter> --results-directory artifacts/ship-plan-1273/complexity-ceiling/extension1 --logger trx;LogFileName=<report>.trx

| Report | Project/filter | Native result |
|---|---|---|
| CI1-red | Trulic.Verification.Tests / FullyQualifiedName~ExternMetadataCoverageTests | exit1;24 executed,12failed/12passed; fixture parse error, not regression proof |
| CI1-red-valid | same corrected fixture | exit1;24 executed,4missing-owner failures/20passed |
| CI1-red-calls | same plus subject calls/source rejection crossing | exit1;36 executed,8missing-owner failures/28passed before adapter change |
| CI1-verification-green | Trulic.Verification.Tests / FullyQualifiedName~ExternMetadataCoverageTests OR TrulicCoverageTests OR DocEvidenceIdentityTests OR PrivateRejectionEvidenceTests OR OutcomeObligationTests | exit0;352pass |
| CI1-compiler-green | Trulic.Compiler.Tests / FullyQualifiedName~DocOutcomeOwnerPopulationTests OR Complexity OR Cyclomatic OR CoLoweredKindConvergenceTests OR BranchSitesTests OR BootstrapSnapshotTests OR DiagnosticCodeContractTests OR TrulicProjectConfigLoaderTests | exit0;558pass |
| CI1-cli-green | Trulic.Cli.Tests / FullyQualifiedName~EvidencePersistenceTests OR DocsCallerCreditTests OR CompileCommandTests.Coverage_ OR CompileCommandTests.DeadOutcome_ | exit0;20pass |
| CI1-bootstrap | Trulic.Compiler.Tests --no-build; UPDATE_GOLDENS=1; FullyQualifiedName~BootstrapSnapshotTests OR DiagnosticCodeContractTests | exit0;9pass; environment removed in finally; no generated semantic bootstrap change |
| CI1-schema | Trulic.Compiler.Tests --no-build; FullyQualifiedName~DocArtifactSchemaTests OR DocEvidenceTests | exit0;16pass |

Each OR above is the full FullyQualifiedName~ predicate joined by a literal pipe, as in the actual invocation. Settings/results/logger follow the common invocation. Bootstrap/schema use --no-build in place of build flags. Exact command strings and source applicability remain recorded in the session and source binding.

Root commands: dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile fix --check; then dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile --update-baseline --report cobertura=artifacts/ship-plan-1273/complexity-ceiling/extension1/trulic.xml. Both exit0; no forced cache reset, remeasurement or baseline assertion change. Preserved sampling advisories stay visible in the complete log. The existing one refused row is excluded only by the existing default failing set; no new dependency exclusion is introduced.

Root structured comparison: baseline-source-attribution.json and root-measurement.json compare complete objects against immutable141 and original1c. No baselines are accepted on counts alone. The pre-existing migration fixture and payloads remain protected. Final focused documentation/citation/output gates and archive/source hash closure follow below. Full gate waits for independent review of this clean delta.

Closure: all60 artifact-staged focused documentation/citation/prose/output gates pass, native exit0. All prior failed history remains. Full native gate HOLD for independent checkpoint review and the parent-reviewed new lower/upstack head carrying main77598fcc. No775 merge or base repair occurs here. Lower141/c075 source/gate evidence retains its actual provenance. Extension1 remains CONSUMED; no further allowance inferred.
