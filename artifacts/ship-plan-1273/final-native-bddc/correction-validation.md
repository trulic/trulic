# Final native gate and the authorized benchmark correction

Gate base: bddc0aadfd596360be90a7c485265e3684cabcb1, independently approved. origin/main was fetched as fe6ef2b85c71fc3242efefd1b8c6a3392739be39 and is already an ancestor. Pre-draft update is NOOP; no history rewrite. The approved f992 dependency stays in the ancestry. Correction source is the saved four-file benchmark delta over bddc, not a relabelled clean-head execution.

Parent approves benchmark-failure-proposal.md before edits and records that decision in evidence-integration/f992-state.md. The single post-loop correction batch is consumed. Prior phase and combined approvals remain retained; no new budget or implicit second batch. Independent parent correction-delta review remains required before publication. Usage unavailable.

## Native evidence matrix

All .NET commands use Release, normal analyzers, sampled grids and four xUnit threads. The complete solution build uses -m:1 -nr:false -p:UseSharedCompilation=false and passes with zero warnings/errors. Verification retains its project-owned allocator runsettings. No heap cap or deadline relaxation. Source/config/runtime identity, exact suite commands, independent discovery, native counters, exit files and hashes are in source.json, commands.jsonl and native-counts-summary.json. Raw reports/logs remain local in this directory.

| Gate | Complete native result | Applicability |
|---|---|---|
| Full compiler | 12360 passed / 0 failed / 0 skipped | Fresh bddc, coverage collected; retained for benchmark-only correction |
| Full verification | SMT 2065 + rest 1487 = 3552 passed, no failures/skips | Fresh complementary shards; retained for benchmark-only correction |
| Full LSP | 1238 passed, no failures/skips | Fresh bddc; retained |
| Full CLI | 294 passed, no failures/skips | Fresh bddc; includes persisted severity replay and strict reader controls |
| Full testing framework | 184 passed, no failures/skips | Fresh normal Release bin paths; adopter/package/dogfood output assertions execute without inherited DLL locks |
| Full analyzers | 69 passed, no failures/skips | Fresh bddc; retained |
| Full E2E | 48203 passed, no failures/skips; 9m02s native duration | Fresh coverage-collected UTC run, no exclusions; retained |
| Workflow namespace filter | 3469 passed, no failures/skips | Fresh explicit filter with TreatNoTestsAsError and a new native report; included in full E2E, not added twice |
| Extension | 463 passed, zero pending; lockfile install, lint and bundle exit 0 | Fresh Node 22.23.4, matching workflow major; retained |
| Five C# coverage inputs | All required reports nonempty; exact population; two merges agree on all six totals | Fresh bddc, ReportGenerator 5.5.11; corrected benchmark source is absent from these inputs |
| Coverage thresholds | Line 276997/283632 = 97.66; branch 103911/114562 = 90.70 | Passes unchanged workflow 97 / 90.5 bars; source coverage is separate |
| Formatting | Exit 0, nothing to fix across 36 root files | Fresh bddc; no Trulic source changes in correction |
| Cold and warm root | Both exit 0, zero remeasured variants, zero survivors; all 42 outputs byte-identical | Fresh no-proof-cache cold run and warm replay; persisted 609-variant evidence retained honestly |
| Generator package | Required analyzer DLL and build props both present | Fresh package, exact entries/hash in generator-package.json |
| Adopter/no-solver probe | 37 files, 2659649 native file bytes, below 8388608; no solver/Roslyn; three Trulic DLLs equal normal-bin DLLs | Fresh packages and isolated NuGet cache avoid cross-branch same-version reuse; normal output paths unchanged |
| Benchmark before correction | Exit 1, five setup failures, two diagnosed causes | Preserved red smoke/probe; no filtered or waived case |
| Benchmark after correction | Exit 0, 39 classes / 182 methods; exact per-class equality to independent BDN discovery | Fresh corrected Release build; all existing self-tests, ledger negative controls and cache workloads execute |

All seven suite projects are independently scanned from current csproj declarations and equal the registered run population. Unfiltered per-project discovery precedes shard selection. Native counters agree with every result. Console discovery can defer theories, escape surrogate characters differently, or truncate long displays: the exact differences remain in local native-counts.json, not silently normalized into equality. Every discovered/executed method population agrees. Complete runtime counts are corroborated against the prior complete same-surface runs; they are not inferred from discovery text alone.

The Windows collation, diagram, lifecycle, hover and invariant-counterexample filters are covered by their complete fresh Windows suites, with the same source/configuration and native host. The native source/IL input proof accompanies retention; no old Debug or dirty result is relabelled as a new execution. Linux/macOS and main-only Linux timezone extremes remain CI-only. Portable Git Bash compare/resource-reader contracts pass. Linux telemetry measure/ABBA attempts lack GNU time/setsid/proc/cgroup facilities here; their exact nonzero attempts and traces remain recorded as unsupported other-OS execution, never local passes. No Ubuntu, WSL or VM is started.

## Exact correction and red/green

Fresh complete native ledgers use the existing fixture's capture path and actual RunReport/LedgerOf owners. A local ignored reflection probe calls those private owners; its isolated corpus copies preserve the frozen source hashes and canonical relative paths. It introduces no shipped capture API. Each native fixture validates its baseline, full independent variant catalog and source/specification controls before measurement. Degree 1, proof/equivalence enabled and the existing wall clock remain unchanged.

correction-ledger-audit.json recursively compares every field of all three freshly measured values. Exactly one field per ledger changes: OutcomeCounts[8] is added as zero. All 5 CLI variants remain row-killed; all 18 LSP variants remain row-killed; both WorstOf variants remain Z3-equivalent. Source hashes, baseline rows, complete identities, reach, row-work, denominator, verdict and equivalence fields match exactly. Production JSON edits preserve every other byte; they are not broad recaptures.

The actual compiled generator probe finds 500 files before and after the body edit. Exactly Bench.Gen25.__TrulicVerificationManifest.g.cs and Gen25Functions.g.cs differ; the other 498 are identical. SourceGeneratorBenchmarks now asserts that exact local pair. Its complete file/name population, emitted compilation/execution, function/row populations, unchanged/identical replacement checks and entire cold/incremental output comparison remain intact. The comment cites the source-bound hasher; no production hasher is changed.

The initial helper invocation forwarded build switches as application arguments and ran only its existing read-only probe; native-ledger-capture.log is not counted as fresh measurement. The final separate build/direct-DLL capture records all three actual captures with exit 0. Likewise the first local coverage parser rejects ReportGenerator's DTD before reading totals; no coverage verdict is inferred there. The final reader ignores the DTD with external resolution disabled and checks the original six fields and unchanged thresholds. These reporting corrections change no production source or gate rule.

## Reproduction commands

The normal suite/coverage commands are recorded exactly in commands.jsonl. Additional commands run from the checkout root:

```powershell
dotnet build src/Trulic.sln -c Release -m:1 -nr:false -p:UseSharedCompilation=false
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj --no-build -c Release -- --list flat
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj --no-build -c Release -- --smoke
dotnet build src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile fix --check
dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile --update-baseline --report cobertura=artifacts/ship-plan-1273/final-native-bddc/trulic-cold.xml
dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile --update-baseline --report cobertura=artifacts/ship-plan-1273/final-native-bddc/trulic-warm.xml
```

Cold cache is archived by verified workspace-bounded Move-Item, not deleted. Root reports stay outside the five C# coverage inputs. Complete baseline/docs enumeration independently bounds the 42-file drift comparison. Native snapshot 0.4 and docs 0.32 remain coordinated. Root 609 variants, zero survivors, all twelve migration identities (2 Proved / 10 Sampled) and retired historical row 6 remain intact; no retired acceptance key appears in the root baseline.

The final correction commit, affected staged text checks and post-commit normal-output/metadata checks are indexed in head-result.json and final-validation.md after execution. Parent delta review, publication and required GitHub CI remain separate. The umbrella is active; configured CC ceiling and later completion audits are outside this correction.
