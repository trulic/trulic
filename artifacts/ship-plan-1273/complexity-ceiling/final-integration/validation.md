# Mechanical checkpoint validation

Exact input head: `9346eb8dadb6998898626da5012329578050148f`. Native Windows, Release, normal analyzers, sampled grids, DOTNET_PROCESSOR_COUNT=4, four xUnit threads and normal build outputs. The existing runner captures each native exit immediately; command-index.json has complete argument vectors, working directories and UTC intervals. No old 9f result receives this SHA.

| Record | Native command | Result |
|---|---|---|
| Merge | git merge --no-commit --no-ff 2be30580d90f5258573d09c99f7a9754a7791d5f | Exit 0, no conflicts. Three documentation files auto-merge; inventory stays exactly upper. |
| Static merge audit | Exact index-to-immutable blob comparison; approved correction/owner preservation; complete diagnostic-code scan | Exit 0. 25 changed non-artifact paths, 23 incoming-exact, two composed docs; all source incoming-exact; nine correction files unchanged; 243 unique codes and one TRULIC3023. |
| B001 | dotnet build src/Trulic.sln -c Release -m:1 -nr:false -p:UseSharedCompilation=false | Exit 0, zero warnings/errors. |
| B002 | dotnet build src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false | Exit 0, zero warnings/errors; normal Release collation child supplied. |
| B003 | UPDATE_GOLDENS=1; dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj --no-build -c Release --settings artifacts/ship-plan-1273/complexity-ceiling/final-integration/native.runsettings --filter FullyQualifiedName~BootstrapSnapshotTests\|FullyQualifiedName~DiagnosticCodeContractTests --results-directory artifacts/ship-plan-1273/complexity-ceiling/final-integration --logger trx;LogFileName=B003.trx | Exit 0, completed; nine executed/nine pass/zero fail or skip. All TRX summary counters match per-result outcomes. UPDATE_GOLDENS removed in finally; no tracked snapshot/inventory drift. |

The already-running build/bootstrap command completes normally after the parent dependency event. It does not start any broad suite. post-bootstrap-input-hashes.json records the complete tracked non-artifact native population at the mechanical checkpoint after these commands. It is not a pre-B001 byte manifest or a final combined-head equivalence proof.

Before-root-hashes captures all 43 existing upper output files. The frozen images retain complete upper and lower baseline/docs inputs. No root command or root-measure script executes; no new metric/hash/row-census result is asserted. Historical approved upper CC640 and 609+2 variants remain measurements of their actual inputs, not a constraint to force over CP1/CP2's future source changes.

The CP1/CP2 hold and exclusive numeric ownership are recorded in dependency-hold.json. Seven full suites, five fresh coverage collectors/two merges, extension full corpus, complete benchmark, packages/adopter/platform/workflow and cold root/drift remain NOT RUN for this mechanical merge. Retained 9f/F1/F3 evidence remains under its original input identity; future source-impact/equivalence audit decides any valid reuse. F2 remains unproven with no semantic repair.

The source/audit integration has no working diff. New artifact JSON/archive integrity and git diff --check are the only closure checks after the hold; no prohibited expensive validation or semantic edit occurs. Fresh parent review follows the updated immutable dependency and final source combination. No external actions. Usage unavailable.
