# Native Release integration validation

Checkout C:/Users/ander/.t3/worktrees/trulic/t3-82b4f041, branch t3/narrow-numeric-kind-domain. Own approved parent 3fdb943de149f40d085c659f85aa4a0c8a3c2ea9; immutable dependency f99216ba7ff6ed60c5f8953e53713adf4fafe26d. These runs test the saved integration patch while the merge is uncommitted. The final source identity and native counters accompany this record; do not attribute them to an earlier clean commit.

Native Windows only. Every .NET command uses Release and normal analyzers. TRULIC_GRIDS=sampled matches the pull-request workflow. No Debug result is relabelled. Other operating systems remain CI-only. The complete final native gate follows independent integration review; no publication or external CI success is claimed here.

## Commands and results

All logs, exit files and native reports named below are local in this directory. Exit status is captured before another command. TRX per-test outcomes and counters must agree. A no-build run uses the preceding normal-analyzer Release build; it does not claim another build.

Standard build/test options: `-c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false`. Report options: `--logger 'trx;LogFileName=<ID>.trx' --results-directory artifacts/ship-plan-1273/evidence-integration`. Commands run from the checkout root unless specified.

| ID | Command / population | Native result |
|---|---|---|
| f992-bootstrap | Compiler.Tests, filter BootstrapSnapshotTests / DegenerateDoc / FrameworkEmissionQualificationTests, UPDATE_GOLDENS=1 | Exit 1; 7 executed, 6 pass / 1 fail. The manual merge incorrectly changed ten expected String values to NumericKind. This is merge feedback, not a new prover red regression. |
| f992-bootstrap-goldens | Compiler.Tests, --no-build, filter BootstrapSnapshotTests / DocArtifactGoldenTests / PrivateDocumentationTests, UPDATE_GOLDENS=1 | Exit 0; 15/15. Corrected merged dogfood produces bootstrap and complete doc goldens; the next normal build compiles them. |
| f992-compiler-release | Full Compiler.Tests with standard options, no filter | Exit 0; 12360/12360, zero skips. Before the placement repair. |
| f992-cli-release | Full Cli.Tests with standard options, no filter | Exit 0; 294/294, zero skips. Before the placement repair. |
| f992-verification-release | Full Verification.Tests with standard options, no filter/exclusions | Exit 1; 3552 executed, 3551 pass / 1 fail, zero skips. Existing Release IL gate finds two omitted UFCS lookup arguments in owned hashing code. Both dependency regressions execute; no exclusion hides them. |
| f992-placement-repair | Verification.Tests, filter ProjectWideWorkPlacementTests / MutationProofAndEquivalenceTests / SampledEquivalenceTests / MutationRatchetTests / MutationEvidenceTests / IncrementalDriver | Exit 0; 160/160. Maps move above per-module work and both consumers use one existing shared analysis set. |
| f992-cli-final | Full Cli.Tests with standard options, no filter | Exit 0; 294/294. Includes current reader corruption controls, persisted warm severity replay, provenance, schema, docs, source paths and output checks. |
| f992-compiler-final | Compiler.Tests, filter Hash / BootstrapSnapshotTests / Manifest / Doc | Exit 0; 703/703. Includes the updated analysis-set consumer and the complete imported UFCS/hash population. |
| f992-lsp-release | Full Lsp.Tests with standard options, no filter | Exit 0; 1238/1238. Current shared-analysis caller scheduling, hover, diagnostics and quick-fix pipeline. |
| f992-verification-final | Full Verification.Tests, -c Release --no-build --no-restore, no filter/exclusions | Exit 0; 3552/3552, zero skips. Current placement repair plus every sampler, SMT, transition, caller/landing and migration control. |
| f992-trust-cleanup | Verification.Tests with standard options, filter DocTrustEntriesTests / MutationEvidenceTests / MutationRatchetTests | Exit 0; 54/54. After deletion of the unused declaration-name helper; no called method changes. |
| f992-e2e-release | Full Compiler.Tests.E2E with standard options, no filter/exclusions | Exit 1; 48203 executed, 48201 pass / 2 fail, zero skips. Missing four harness audit rows; coarse raw-error census matches mutation Variants beside an unused ErrorDecl helper. The former dependency E2E errors are absent. |
| f992-e2e-final | Full Compiler.Tests.E2E with standard options, no filter/exclusions | Exit 0; 48203/48203, zero failures/skips, native duration 8m25s. Source includes the four explicit audit rows and deletion of the unused helper. Both former dependency failures execute and pass. |
| f992-staged-corpus | Release --no-build recheck of CitationIntegrityTests / ProseSeverityClaimTests / DerivedProseClaimTests after staging final evidence | Exit 1; 33 executed / 31 pass / 2 citation failures. A generic JSON failure-list key looks like a test type to the existing citation rule. Rename the owned field to Failures; retain every native failure name and leave the citation rule unchanged. |
| f992-staged-corpus-final | Same complete three-class Release --no-build population after the report-key repair | Exit 0; 33/33, zero failures/skips. No production code or citation gate changes. |
| f992-final-population | Release --no-build check of harvested claim census, code-mention classification, tracked corpus equality and every severity claim after final report data | Exit 0; 4/4, zero failures/skips. Uses the preceding normal-analyzer Release E2E binary. |

Compiler/CLI/LSP/verification project paths are respectively `src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj`, `src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj`, `src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj`, `src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj`; the full E2E path is `src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj`. Each line above is `dotnet test <project> <options> <filter/report options>` with the exact ID for its logger. No solution-wide concurrent test invocation is used.

Recorded affected commands (environment TRULIC_GRIDS=sampled; commands execute separately, with the process exit saved before reading the log; source applicability follows the table):

```powershell
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=f992-cli-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~Hash|FullyQualifiedName~BootstrapSnapshotTests|FullyQualifiedName~Manifest|FullyQualifiedName~Doc' --logger 'trx;LogFileName=f992-compiler-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=f992-lsp-release.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=f992-verification-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~DocTrustEntriesTests|FullyQualifiedName~MutationEvidenceTests|FullyQualifiedName~MutationRatchetTests' --logger 'trx;LogFileName=f992-trust-cleanup.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=f992-e2e-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~CitationIntegrityTests|FullyQualifiedName~ProseSeverityClaimTests|FullyQualifiedName~DerivedProseClaimTests' --logger 'trx;LogFileName=f992-staged-corpus-final.trx' --results-directory artifacts/ship-plan-1273/evidence-integration
```

## Extension red/green

Working directory vscode-extension. Lockfile install uses `npm ci` (exit 0; no lockfile edit). Native npm output notes 14 dependency advisories; this integration does not upgrade packages. The final test runner also notes a Vite close timeout after tests complete; its process exits 0 and all recorded tests complete. Neither warning is counted as a test failure or silently omitted from the evidence.

- Initial `npm run lint` and `npm run compile`: exit 0. `npm test -- --reporter=json --outputFile=../artifacts/ship-plan-1273/evidence-integration/f992-extension-tests.json`: exit 1, 457 executed / 456 pass / 1 fail. The whole tracked-source sweep rejects legitimate built-in spellings in NumericKind variant declarations.
- `f992-variant-context-red`: `npm test -- test/grammarInvariants.test.ts test/grammarScopes.test.ts -t 'declared variant name|distinguishes built-in spellings' --reporter=json --outputFile=../artifacts/ship-plan-1273/evidence-integration/f992-variant-context-red.json`. Exit 1; six executed and failed, 197 outside the filter. The full sweep failure and these role controls establish red before the repair.
- Final `npm run lint` (f992-extension-lint3) and `npm run compile` (f992-extension-compile2): exit 0. Full `npm test -- --reporter=json --outputFile=../artifacts/ship-plan-1273/evidence-integration/f992-extension-final.json`: exit 0, 463/463, no pending cases. Declaration markers retain the existing painted variant scope. Type-use negative controls and exact union/error/enum payload/signature arrays remain active.
- An intermediate attempt used an incorrect relative path for the grammar edit; its failing test report is preserved as f992-extension-green and supplies no green evidence. No failed command is relabelled as successful.

## Root measurement, schema and source attribution

Root command: `dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile --update-baseline`, with TRULIC_GRIDS=sampled.

- f992-root-cold: exit 0; 1129 Verified, one existing Email check encoder refusal, 1130 total. The own schema-0.4 baseline remeasures 265 variants across 52 changed declarations. Total data becomes 609 variants, zero survivors.
- f992-root-full: exit 0; same 1130 claims and all 609 variants freshly measured across 127 declarations with variants, after the placement repair. Both prior caches and baseline are preserved by workspace-bounded Move-Item archives before this run. No deletion, second checkout or copied primary output is used.
- f992-full-remeasurement-comparison.json compares every complete declaration entry against the incremental result: no difference. Thus the normalized shared analysis leaves measured evidence unchanged; no stale verdict is pinned to pass.
- f992-root-warm: exit 0; zero variants from zero changed declarations, all 42 baseline/docs files byte-identical. f992-output-hashes.json and f992-drift-validation.json retain the complete SHA-256 comparison.
- f992-measurement.json retains all twelve exact migration identities and actual sample data: two Proved / ten EquivalentBySampling. It records historical String/current NumericKind edit spellings, required/actual input counts, seed, losses, boundaries, domains and complete-assignment digest. Retired row 6 and the fixture remain unchanged. The new root has no Accepted or Reason key.
- Baseline schema 0.4/catalog 2 and doc schema 0.32 remain coordinated. Proof cache persistence remains the dependency's existing model, keyed by the toolchain fingerprint; no second sample/proof schema is introduced.
- Docs: 36 modules, 188 owners, CC 623; 651 outcomes = 648 rows + one proof + two plain arrows with no row owed. Native mutation mix: 557 rows, 5 defects, 28 analysis, 0 proofs, 9 Z3-equivalent, 10 sampled-equivalent; zero survivors/no-oracle/unassessed.

Source audit command: `dotnet run --project artifacts/ship-plan-1273/evidence-integration/hash-audit/hash-audit.csproj -c Release --no-restore` (exit 0, f992-hash-audit-final.log). This one-off report invokes the actual merged LogicHasher reference-graph and specification-block collector by reflection, rather than reimplementing dependency discovery. Old source comes from git show 3fdb943d:path, parsed by the merged compiler; this does not certify old-program execution. The helper project is local investigation code, not a new shipped harness or CI claim. Permanent hash/UFCS regression coverage remains in the existing tests.

All four Logic and 101 Rows deltas are source-attributed in f992-hash-audit.json. Direct logic changes are CapabilityPolicy.DeclaredCapability and SmtEncodingPolicy.RefusalCause/RefusalOwnershipOf; CapabilityPolicy.SlotType changes transitively. Forty-six direct specification edits reach all changed judging-row sets. No changed hash has an empty cause. The one added mutation belongs to the new UnencodedCapabilityInput arm; its row distinguishes it. Before-parent measurements are preserved locally and identified by immutable commits.

Independent integration review remains pending. The final native gate also needs the framework's normal outputs, other applicable projects/platform checks and exact final-head confirmation, under parent sequencing. No exclusions, old Debug counts or another checkout's results can replace that gate.
