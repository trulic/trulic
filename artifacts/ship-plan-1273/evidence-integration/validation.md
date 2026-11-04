# Native Windows validation index

Working directory: C:/Users/ander/.t3/worktrees/trulic/t3-82b4f041. SDK: .NET 10. Builds below are Debug unless stated. Source is the uncommitted integration patch over 69ab1b1d, not a clean-head gate. Logs and TRX files are local under this directory. No Ubuntu or external CI was run. Final reviewed primary/main integration is still pending.

The current code and output are preserved by the checkpoint commit that contains this record. Later base reconciliation invalidates affected binder, hashing, row routing, schema, codegen and generated-output checks; retained pre-integration results are not relabelled as merged-head evidence.

| ID | Evidence / result | Applicability |
|---|---|---|
| HASH-RED | hash-population-red.trx: 3 executed, 0 passed, 3 failed; runtime assertions on the unfixed LogicHasher from 69ab. Adding an unimported Evidence union changes 6 logic / 6 specified / 11 rows hashes in actual MutationPolicy | Demonstrated red; helper restored afterward. HashBindingIdentityTests covers the fixed population and resolution routes. |
| PERSIST-RED | persistence-red.trx: 3 executed, 0 passed, 3 failed | Missing verdicts, forced sampled reruns and empty Accepted still allowed. persistence-green3.trx: 3/3 passed. |
| CELL-RED | transition-reference-red.trx: 1 executed, 1 failed | Actual arrow references [0,0] versus expected [1,1]. Later CLI pipeline runs cover the repair. |
| COMPILER-NATIVE | compiler-native-final.trx / .exit: exit 0, completed 12317/12317 passed, normal analyzers | Predates the final implicit rejection-domain collection repair. |
| RENDER-NATIVE | compiler-render-native.trx / .exit: exit 0, completed 1298/1298 passed, normal analyzers | Includes the plain-arrow/no-row-owed render clarification; predates implicit rejection-domain repair. |
| VERIFY-NATIVE | verification-native-final.trx / .exit: exit 1, completed 2651, 2645 passed / 6 failed | Three hash-derived witness pins and one implicit-domain oracle defect repaired. One scheduler timing failure did not reproduce in REPAIR-93. One old ArrowMutationRunnerTests classification is repaired by approved dependency 765ace94; do not duplicate that primary edit. |
| REPAIR-93 | checkpoint-verification-repair.trx: exit 0, completed 93/93 passed | Migration sampling, reader metadata controls, exact mapping, implicit-domain oracle, alias witnesses and scheduler. RunAnalyzers=false for implementation feedback; current normal-analyzer validation follows. |
| CLI-NATIVE-OLD | cli-native-checkpoint.trx / .exit: exit 1, completed 278, 275 passed / 3 failed | Three expected doc strings omitted the new evidence blocks; repaired. cli-output-repair.trx passed 12/13, identifying Clamp CC 2 rather than the initial mistaken pin 3. |
| LSP-FEEDBACK | lsp-first.trx: completed 49/49 passed | RunAnalyzers=false, preliminary persisted mutation status/hover/quick-fix coverage. Normal-analyzer validation remains required. |
| ROOT-COLD | root-cold.log / .exit: exit 0; 1127 verified + 1 existing refusal; 608 variants, 127 declarations with variants, zero survivors | Schema 0.4, catalog 2, 294 declaration entries; actual 12 migration identities reproduce 2 Proved + 10 Sampled. All sampled attempts/comparisons 1000, seed 1285, exclusions/loss 0. Before final implicit-domain/render/base updates. |
| ROOT-WARM | root-warm.log / .exit: exit 0, zero measured variants | All 42 baseline/docs files byte-identical to the cold output. cold-output-hashes.json and root-drift-validation.json preserve the comparison. Later root regeneration must supersede this measurement. |

Full native commands for the project runs use this form, with the named project/report above:

```powershell
dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=compiler-native-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=verification-native-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=cli-native-checkpoint.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
```

REPAIR-93 uses the verification project and additionally `-p:RunAnalyzers=false --filter 'FullyQualifiedName~MutationRatchetTests|FullyQualifiedName~MutationEvidenceTests|FullyQualifiedName~SampledEquivalenceTests|FullyQualifiedName~SameNamedFunctionWithALocalAliasReference|FullyQualifiedName~AliasResolutionProofTests|FullyQualifiedName~SmtWorkSchedulerTests'`, with `checkpoint-verification-repair.trx`. A new complete four-assessment provenance mapping fact was added after this run and requires the next run.

Each recorded process status is captured before subsequent commands. TRX counters independently establish that tests executed. Exploratory builds, fixture repairs and stale-output failures remain visible rather than counted as green. Source attribution for the initial integration is in integration-base.json; root-migration-measurement.json preserves full per-identity sample data. Reports are not permission to publish. Full native gate follows independent review on the final integrated head.

## Checkpoint repair runs

These runs use the current production mechanism, including the implicit rejection-domain repair. The last CLI production edit changes only the help Description attribute; HELP-GREEN covers that output after CLI-NATIVE.

| ID | Exit / complete native counters | Record |
|---|---|---|
| CLI-NATIVE | 0; 278 executed / 278 passed / 0 failed / 0 skipped | cli-native-repair-final.log, .exit, .trx |
| VERIFY-AFFECTED | 0; 867 executed / 867 passed / 0 failed / 0 skipped | verification-native-affected-repair2.log, .exit, .trx |
| LSP-NATIVE | 0; 158 executed / 158 passed / 0 failed / 0 skipped | lsp-native-affected.log, .exit, .trx |
| HELP-RED | 1; 9 executed / 8 passed / 1 failed / 0 skipped | help-retirement-red.log, .exit, .trx; no-build against the previous binary and the corrected whole help golden |
| HELP-GREEN | 0; 9 executed / 9 passed / 0 failed / 0 skipped | help-retirement-green.log, .exit, .trx; normal analyzers. The build retries a locked CLI output until the standalone root command exits, then succeeds. |
| E2E-AFFECTED | 1; 9672 executed / 9667 passed / 5 failed / 0 skipped | e2e-native-affected.log, .exit, .trx. README and obsolete transition expectation await primary dependency. New files/Markdown need staging for two corpus/index comparisons; authored claim census repair is local. |
| ROOT-CHECKPOINT | 0; 1127 verified / 1 existing refusal; 19 variants from 9 changed declarations remeasured; zero survivors | root-checkpoint.log, .exit; checkpoint-measurement.json has all 608 retained variants and twelve migration identities |
| ROOT-CHECKPOINT-WARM | 0; zero measured variants; all 42 output files identical | root-checkpoint-warm.log, .exit; checkpoint-output-hashes.json and checkpoint-drift-validation.json |

The first VERIFY-AFFECTED attempt fails compilation on a nullable enum expected-array type in the new test; zero tests execute. It is superseded by repair2, never counted as test evidence. The older whole-project verification failure remains recorded; the affected run excludes exactly `EveryArrowEdit_IsToldApartByTheRowsTheChainOwes`, whose obsolete expected classification is already corrected in the pending approved primary dependency.

Commands (same working directory and standard options as above):

```powershell
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=cli-native-repair-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter '(FullyQualifiedName~Mutation|FullyQualifiedName~ConjectureSampler|FullyQualifiedName~ProofDischarge|FullyQualifiedName~SmtEncoder|FullyQualifiedName~AliasResolution|FullyQualifiedName~Incremental|FullyQualifiedName~DocTrust|FullyQualifiedName~Coverage)&FullyQualifiedName!~EveryArrowEdit_IsToldApartByTheRowsTheChainOwes' --logger 'trx;LogFileName=verification-native-affected-repair2.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~MutationStatusTests|FullyQualifiedName~HoverHandlerTests|FullyQualifiedName~LiveVerification|FullyQualifiedName~Incremental|FullyQualifiedName~Diagnostic' --logger 'trx;LogFileName=lsp-native-affected.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj --no-build --no-restore --filter FullyQualifiedName~HelpRenderingTests --logger 'trx;LogFileName=help-retirement-red.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~HelpRenderingTests --logger 'trx;LogFileName=help-retirement-green.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~Doc|FullyQualifiedName~Citation|FullyQualifiedName~ProseSeverity|FullyQualifiedName~ProbeCorpus|FullyQualifiedName~Corpus|FullyQualifiedName~GateProvenance|FullyQualifiedName~EndToEndTests|FullyQualifiedName~CodeGenCompilationTests' --logger 'trx;LogFileName=e2e-native-affected.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet src/Trulic.Cli/bin/Debug/net10.0/trulic.dll compile --update-baseline
```

The root command runs twice: checkpoint and warm. The warm comparison snapshots every direct generated document plus the baseline by SHA-256 before the second command and checks all 42 afterward. The measurement reads the unchanged historical migration fixture and requires each exact operator/occurrence identity and expected measured verdict. It remaps only the approved NumericResult/SumResult parameter spelling from String to NumericKind, as the committed migration regression does; it records both spellings. This one-off root data check complements, not replaces, the CI migration test.

## Final local population checks

COMPILER-CHECKPOINT: exit 0, 701 executed / 701 passed / 0 failed / 0 skipped, normal analyzers. Records: compiler-checkpoint-affected.log, .exit, .trx. This supersedes the earlier source limitation for hashing, manifests and doc outputs after the implicit-domain repair.

E2E-STAGED-CORPUS: exit 0, 33 executed / 33 passed / 0 failed / 0 skipped, normal analyzers. Records: e2e-staged-corpus.log, .exit, .trx. This repairs the three owned population/corpus failures from E2E-AFFECTED. Complete claimed-code set and warning count remain unchanged; authored claim count moves from 162 to 163. The remaining README/transition expectation failures require the already-reviewed primary dependency. They are not green or waived.

```powershell
dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~Hash|FullyQualifiedName~Manifest|FullyQualifiedName~Doc' --logger 'trx;LogFileName=compiler-checkpoint-affected.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~CitationIntegrityTests|FullyQualifiedName~ProseSeverityClaimTests|FullyQualifiedName~DerivedProseClaimTests' --logger 'trx;LogFileName=e2e-staged-corpus.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
```

The final source-only follow-through shortens a stale CLI test comment; it changes no executable code or output. checkpoint-source-identity.json pins the final source files. Native counters are preserved in checkpoint-native-counts.json. Neither this checkpoint nor the earlier tests certify the pending final dependency merge. No source overlap currently blocks independent implementation; final integration needs the parent-supplied immutable approved SHA.

E2E-FINAL-POPULATION rechecks the complete staged tree after the final report/comment edits: exit 0, 4 executed / 4 passed / 0 failed / 0 skipped. It uses the existing normal-analyzer binary with `--no-build --no-restore --filter 'FullyQualifiedName~TheHarvestedClaims_AreExactlyTheProseThisTreeCarries|FullyQualifiedName~EveryCodeMentionInTheTree_IsClassified|FullyQualifiedName~TheGovernedCorpus_EqualsTheTrackedSourceAndDocumentationPopulation|FullyQualifiedName~EveryProseSeverityClaim_MatchesTheDeclaredSeverity'`; logger/report name is e2e-final-population.trx, with matching .log and .exit files in this directory. This is a targeted recheck, not a new full E2E or integrated gate claim.
