# Pinned #1314 integration validation

Own parent f612ea68829be5f0fd5722fb2ddf6796176e5856; incoming immutable main 2f30684a103ed812045c95bc9244ac9f43f79f6f; common ancestor fe6ef2b85c71fc3242efefd1b8c6a3392739be39. Runs below test the saved uncommitted automatic merge, not a relabelled clean commit. Source identity accompanies the checkpoint. Usage unavailable.

Native Windows only, .NET 10, Release, normal analyzers. Build: `dotnet build src/Trulic.sln -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false`. Exit 0, zero warnings/errors. TRULIC_GRIDS=sampled, DOTNET_PROCESSOR_COUNT=4 and xUnit.MaxParallelThreads=4; verification retains its csproj-owned runsettings. No heap cap, deadline relaxation, test exclusion or other-OS startup.

| Record | Complete native result | Scope |
|---|---|---|
| bootstrap | Exit 0, 15 passed / zero failed or skipped | BootstrapSnapshotTests / DocArtifactGoldenTests / PrivateDocumentationTests, UPDATE_GOLDENS=1; regeneration produces no content delta |
| Trulic.Compiler.Tests | Exit 0, 12360 passed / zero failed or skipped | Full project, normal merged callers |
| Trulic.Verification.Tests | Exit 0, 3578 passed / zero failed or skipped | Full project; incoming written-type/landing grids plus owned equivalence/sampling/conversion/persistence/migration controls |
| Trulic.Lsp.Tests | Exit 0, 1239 passed / zero failed or skipped | Full project including shared forall symbol ownership |
| Trulic.Cli.Tests | Exit 0, 294 passed / zero failed or skipped | Full project including strict baseline reader and persisted sampled policy replay |
| Trulic.Testing.Tests | Exit 0, 184 passed / zero failed or skipped | Full normal-bin framework/adopter/package/dogfood contracts |
| Trulic.Analyzers.Tests | Exit 0, 69 passed / zero failed or skipped | Full compiler-consumer project |
| Trulic.Compiler.Tests.E2E | Exit 0, 48203 passed / zero failed or skipped; 5m22s | Full unexcluded pipeline/emit/execute/corpus/workflow population, UTC |
| staged-affected | Exit 0, 35 passed / zero failed or skipped | Citation, prose, derived corpus and documentation ownership after staging the complete integration evidence |
| extension | Lint/test/bundle exit 0; 463 passed assertions / zero failed or pending | Fresh Node 22.23.4; the incoming adopter fixture changes an invariant-sweep input |
| benchmark | Exit 0; 39 classes / 182 methods | Complete smoke with exact independent BDN per-class mapping; all negative/source/catalog/cache controls remain |
| root cold/warm | Both exit 0; zero newly measured variants, zero survivors; 41 documents regenerated | No-proof-cache cold plus warm. All 42 baseline/docs files remain byte-identical |

All seven test projects are independently scanned from current csproj declarations and compared to the selected full run set. Unfiltered discovery precedes execution. native-counts.json checks every native per-result outcome against every summary counter and native exit; method populations agree. Deferred theories, surrogate escapes and truncated console displays remain explicit limitations of exact discovery case identity. Raw logs, native TRX and commands.jsonl remain local. A four-state or nine-state mapping is never inferred from one success string.

Each suite command is recorded exactly in commands.jsonl. The common form is `dotnet test src/<project>/<project>.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=<project>.trx' --results-directory artifacts/ship-plan-1273/base-1314 -- xUnit.MaxParallelThreads=4 RunConfiguration.TreatNoTestsAsError=true`. No-build follows the successful normal-analyzer solution build; it does not claim another build. Bootstrap uses the same options with its three-class filter. Environment overrides are per command, not permanent machine settings.

Additional commands: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj --no-build -c Release -- --list flat`, then `-- --smoke`; `dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile --update-baseline --report cobertura=<this-directory>/source-cold.xml`, then source-warm.xml. Source coverage stays separate from the five C# reports. The existing cache is archived by workspace-bounded Move-Item, not deleted. Extension uses the same committed-lockfile installation and isolated Node 22 executable as the approved parent; its changed corpus is tested fresh. Existing Vite close-timeout output follows completed assertions and exit 0; it is retained in the log.

## Every changed count/hash

test-population-deltas.json records every changed method population. Verification moves 3552 to 3578 (+26); LSP moves 1238 to 1239 (+1). All differences come from incoming #1314 tests, including replacement of old parameter-first expectations. Compiler and E2E populations have zero method/count delta. No integration-authored test source changes or removed migration identity.

root-attribution.json compares all 294 complete baseline entries and the entire docs model against the premerge archives: zero Logic delta, zero Rows delta, zero verdict/count/provenance delta. All twelve migration objects match exactly, two Proved and ten EquivalentBySampling, including seed 1285/count 1000/loss zero and complete boundary/prover provenance. Historical thirteen-row fixture and retired row 6 remain. The new root has no retired acceptance/reason key. Root 609 variants remain 557 row, five defect, 28 analysis, nine Z3-equivalent and ten sampled-equivalent, with all other buckets zero. No old measurement is claimed as a fresh 609-variant run.

Docs remain 36 modules, 188 owners, CC 623 and 651 outcomes (648 by row, one proof-only and two plain arrows that owe no row). Bootstrap outputs have no content delta. The only changed Trulic source is the incoming excluded test fixture; no root module source changes. Therefore zero root hash/count delta is source-attributed, not assumed. warm-drift.json and full before/cold/warm SHA-256 maps independently bound every output file.

## Limits, history and next gate

An initial local orchestration invocation reused a typed PowerShell XML variable as a project-name loop variable and stopped before tests. It supplies no test evidence; the final script invocation runs all seven projects. An initial one-off attribution read mixed explicit UTF-8 with the Windows locale default and falsely differed on Unicode edit labels. Raw binary hashes proved the archive/disk equality; the corrected explicit-UTF-8 whole-model comparison above is the evidence. Neither reporting correction changes production source or a gate rule.

F3 cold telemetry stdout contamination is a known pending CC-owned repair, not duplicated here; full E2E does not reproduce it in this execution. The CC analyzer convergence rows remain outside this branch. F2 startup timing remains an investigation, with no production race asserted. These ownership boundaries do not waive publication checks.

Correction review APPROVE is explicitly scoped to immutable f612 and remains retained; the correction budget is CONSUMED. This base integration still requires independent parent review and its invalidated full native gate afterward. The prior five C# coverage reports are not retained across changed binder/SMT inputs. Package/platform/final-publication checks must be evaluated on the final reviewed head; this integration-phase matrix is not the next full gate. Other operating systems are CI-only. No external actions, extra checkout, subagent, CC implementation change or publication occurs.
