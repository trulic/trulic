# BenchmarkDotNet results: test and mutation performance spike

Date: 2026-10-13. Measured source: `c4aa038bf36214885c912a5b4d9938bc928cd2ba`, local branch `spike/test-mutation-performance`. This refresh establishes a current baseline; it changes benchmark validation and adds one workload, not compiler performance. The [main spike](2026-10-13-test-mutation-performance.md) contains the separate before/after experiments.

## Findings

- **Repeat preparation dominates loaded row execution.** On the 25-function/50-row fixture, emission averages 10.393 ms, Roslyn compilation/loading 152.447 ms, and execution of preloaded entries 0.00839 ms. The full verification run averages 585.315 ms. These separately warmed stages omit other full-run work; do not treat their sum or difference as an end-to-end profile. Profile analysis, reference preparation, discharge, discovery, and repeated compilation before assigning percentages.
- **Generator edits retain almost all allocation.** A fresh 50-file driver averages 359.615 ms and 603.865 MiB allocated per operation. A one-file body edit averages 313.210 ms and 600.161 MiB; adding a function averages 314.748 ms and 602.168 MiB. The mean latency differences are exploratory; their confidence intervals overlap. Setup proves that the body edit changes the selected function result and exactly 51 outputs. Conservative simple-name references make all 50 manifests change. Shared project analysis and narrower dependency invalidation are the next candidates.
- **Native mutation generation is cheap relative to execution.** Generating six variants averages 0.128 ms; emitting, compiling, loading, and executing one distinguished variant averages 175.682 ms. Full six-variant sweeps average 863.211 ms serial and 336.365 ms at default parallelism. The observed mean ratio is 2.57, with wide confidence intervals. Parallel allocation is higher: 167.057 versus 111.915 MiB per operation. This compares existing configurations, not an implemented speedup.
- **Analysis allocation deserves profiling.** Shared analysis averages 2.570 ms and 4.283 MiB per operation. The 188-declaration synthetic case averages 83.528 ms and 136.528 MiB, but emits 30 missing-verification errors. It is a diagnostic-producing workload. Shared and the import fixture have no diagnostics.
- **Exports are a secondary cost.** At 5,000 entries, TRX averages 25.567 ms and 18.105 MiB; JUnit averages 3.794 ms and 5.644 MiB. These are different output formats; switching formats is not a semantics-preserving optimization.

The [workload audit](2026-10-13-benchmarkdotnet-assessment.md) records exact fixture sizes and missing measurements. These cases do not establish ordinary generated business-rule throughput or a ranking against other languages.

## Measurements

All 25 selected cases completed in **335.450 seconds**, below the 1,800-second cap. BenchmarkDotNet 0.14.0 uses one launch, three warmups, and three measured iterations per case. Every result has three finite measurements; no cases are missing or unexpected.

Machine: Intel Core i9-13900H, 20 logical processors, Windows 11 10.0.26300.9550; SDK 10.0.400, runtime 10.0.12, x64, concurrent workstation GC. BenchmarkDotNet could not identify the processor through its own inventory; the supplemental host inventory identifies it. BenchmarkDotNet selects High performance during each class and reports restoring Balanced after each class. No agent builds or tests overlapped timing; existing IDE processes remained active. The fresh child output contains 14 example and three standard-library files.

| Method | Mean (ms) | Standard deviation (ms) | Managed allocation (MiB/op) |
| --- | ---: | ---: | ---: |
| `Analysis.Analyze_Shared` | 2.5696 | 0.098934 | 4.283 |
| `Analysis.Analyze_Large` | 83.528 | 5.4129 | 136.528 |
| `Analysis.Analyze_WithImport` | 3.2116 | 0.14360 | 5.088 |
| `CodeGen.Emit_Shared` | 1.1477 | 0.046640 | 2.110 |
| `CodeGen.Emit_Large` | 6.8794 | 0.28798 | 18.481 |
| `MutationSweep.Sweep_Serial` | 863.21 | 50.035 | 111.915 |
| `MutationSweep.Sweep_DefaultParallel` | 336.36 | 42.146 | 167.057 |
| `MutationVariant.VariantGeneration` | 0.12825 | 0.00028331 | 0.341 |
| `MutationVariant.VariantExecution` | 175.68 | 10.046 | 17.826 |
| `MutationVariant.BaselineRowExecution` | 167.15 | 8.2571 | 18.259 |
| `Parser.Parse_Shared` | 0.012498 | 0.00046661 | 0.042 |
| `Parser.Parse_MixedLarge` | 0.090380 | 0.0022317 | 0.353 |
| `SourceGenerator.Cold_10Files` | 51.525 | 3.9770 | 108.381 |
| `SourceGenerator.Cold_50Files` | 359.62 | 6.5570 | 603.865 |
| `SourceGenerator.IncrementalEdit_50Files` | 314.75 | 1.0011 | 602.168 |
| `SourceGenerator.IncrementalBodyEdit_50Files` | 313.21 | 16.234 | 600.161 |
| `TestResultExport.Trx_Small` | 0.51906 | 0.015295 | 0.741 |
| `TestResultExport.Trx_Large` | 25.567 | 2.8386 | 18.105 |
| `TestResultExport.JUnit_Small` | 0.10305 | 0.0028161 | 0.246 |
| `TestResultExport.JUnit_Large` | 3.7937 | 0.093134 | 5.644 |
| `VerificationRuntime.FunctionVerify_Single` | 73.328 | 0.94278 | 4.049 |
| `VerificationRuntime.FunctionVerify_Fifty` | 585.31 | 92.975 | 69.400 |
| `VerificationRuntime.Phase_EmitAll` | 10.393 | 0.73231 | 24.501 |
| `VerificationRuntime.Phase_RoslynCompile` | 152.45 | 4.0502 | 7.600 |
| `VerificationRuntime.Phase_ExecuteEntries` | 0.0083906 | 0.00044229 | 0.036 |

The [machine-readable record](2026-10-13-benchmarkdotnet-results.json) preserves each iteration, complete statistics and confidence intervals, managed allocation, exact selection, source/assembly identifiers, and raw-report digests. Three iterations produce wide 99.9% confidence intervals; these measurements identify follow-up work, not regression thresholds or stable small speedups.

Allocation means bytes allocated per operation, not peak or retained memory. On this runtime, the [pinned BenchmarkDotNet implementation](https://github.com/dotnet/BenchmarkDotNet/blob/v0.14.0/src/BenchmarkDotNet/Engines/GcStats.cs) uses process-wide managed allocation, including worker threads; it excludes native solver allocations. The parser, analysis, and direct-emitter large fixtures differ, so their times cannot be added into compiler phases. Direct-emitter results do not prove the emitted large program passed semantic verification.

## Validation and evidence

- Release build: exit 0, no warnings or errors.
- Documentation checks: all three `UnfalsifiableSurfaceTaxonomyTests` plus `CitationIntegrityTests.EveryCitedTestTypeExists` and `EveryCitedProbeExists` pass: five tests, no failures or skips, exit 0.
- Full benchmark smoke: before, 150 methods in 27 classes; after, 151 methods in 27 classes. Both exit 0. Smoke wall times are 29.327 and 38.132 seconds. The added setup checks deliberately add validation work; this is not a speed comparison. Parameterized classes use only their first parameter value in smoke.
- [SourceGeneratorBenchmarks.Setup](../../src/Trulic.Benchmarks/SourceGeneratorBenchmarks.cs) validates exact generated files, function/row populations, compiled output behavior, and cold/incremental equality. The no-op body edit demonstrated red: `Compute0(3,3)` returned 9 instead of 6. The actual edit and the complete changed-output guard pass.
- [MutationSweepBenchmarks.Setup](../../src/Trulic.Benchmarks/MutationSweepBenchmarks.cs) pins complete identities, all outcome counts, oracle/row counts, reach, denominator membership, and counters. Its counterfactual missing-variant report demonstrated red against the old guard; the final serial and parallel checks pass. Both setup guards run through CI smoke. They do not assert latency.
- A one-off runtime readout confirms 20 .NET processors and a materialized list of exactly 50 Verified phase results. The full runs produce exactly one and 50 Verified results; Failed, Unverified, and Refused counts are zero. The 25 targets have two rows each, and the full 50-row run includes every phase row key. This readout is not a new CI assertion.
- Analysis diagnostic counts were read once from the actual selected fixtures. Their exact values are preserved in the JSON; this readout is not a new CI assertion.

An initial root-directory launch found duplicate benchmark project files in old local worktrees. It returned exit 0 but executed zero cases. Those results are rejected and preserved separately. The accepted run starts in `src/Trulic.Benchmarks`, which removes the project-discovery ambiguity. The benchmark entry point returns zero after BenchmarkDotNet failures, so acceptance checked the exact 25 result identities and their finite statistics as well as the process status.

Raw logs and JSON reports remain under ignored `artifacts/performance-spike-20261013/benchmarkdotnet/`; the committed JSON preserves their statistics and hashes if those local artifacts disappear. Old March reports have no source SHA and differ in runtime/configuration. They are historical context, not this run’s before measurements.

## Reproduce the selected run

From `src/Trulic.Benchmarks`, build Release and run the recorded method filters with `--exporters JSON --allStats --stopOnFirstError --buildTimeout 300`. Use `--artifacts` with an absolute output path. The JSON contains the exact argument list. The local launcher stops its own process tree at 30 minutes; it does not run the full mutation population or the complete 168-case timing suite.

Repeat decision-driving cases with more launches and controlled host load after a proposed optimization. Keep workloads, outcomes, runtime, and configuration identical for a before/after comparison. Priorities are reusable compilation/preparation, whole-project analysis allocation, source-generator invalidation, and measured concurrency budgets.

## October 14: unchanged generator inputs

[SourceGeneratorBenchmarks.Setup](../../src/Trulic.Benchmarks/SourceGeneratorBenchmarks.cs) now checks two additional workloads against all 500 validated outputs: an unchanged warm driver and replacement of one file object with identical path and text. Each invocation starts from the same warm driver.

| Workload, 50 files | Mean (ms) | Managed allocation (MiB/op) |
| --- | ---: | ---: |
| Fresh driver | 351.954 | 555.071 |
| Unchanged warm inputs | 0.508 | 0.200 |
| Identical-content replacement | 340.235 | 551.215 |
| One-file body edit | 577.590 | 551.231 |

The identical-content replacement still incurs nearly the fresh driver's allocation. Content-based reuse is a candidate for a separate spike; this run implements no generator optimization and measures no complete build. The body-edit fixture still changes 51 outputs because its modules share function names. A real import graph and end-to-end incremental builds remain separate measurements.

All four cases complete in 146.228 seconds under a 15-minute limit, with one launch and three measured iterations each. All four child logs report .NET 10.0.13 on the frozen Windows host; all 2,069 input hashes remain unchanged. These exploratory means are not a before/after comparison with the October 13 results. The accompanying JSON records statistics, source hashes, commands, and local receipts.

[VerificationRuntimeBenchmarks.Setup](../../src/Trulic.Benchmarks/VerificationRuntimeBenchmarks.cs) now gates exact verify-row identities, full source paths, outcome states, and the complete 50-row loaded execution. The full runner's synthetic VC population remains unpinned; its states must all be Verified. Separate controls demonstrate that the original guards accepted an extra row and invalid emitted C#. The final Release build has no warnings or errors, and all 159 benchmark methods across 31 classes pass smoke. Smoke uses the first declared parameter value and enforces no timing threshold.

## October 14: content reuse comparison

The generator now compares exact path and nullable content before parsing module and configuration inputs. [CodegenPathParityTests](../../src/Trulic.Compiler.Tests.E2E/CodegenPathParityTests.Incremental.cs) checks cached work and complete fresh-output equivalence across identical replacements, actual edits, error recovery, configuration moves, dependency changes, and cancellation. The final paired run has 10 expected cache failures among 30 tests before the change and 30 passing tests after it. All 130 tests in the owner class and all 159 benchmark methods pass after baseline source bytes are synchronized into the candidate checkout.

The same four benchmark methods run in baseline/candidate/candidate/baseline order, with exclusive agent CPU scheduling and a 15-minute limit per invocation. Each invocation completes in 134–171 seconds. Each method has three measured iterations per launch; the accompanying JSON retains every launch, input manifest hash, raw-result hash, and test receipt.

| Identical-content replacement, 50 files | Baseline | Candidate |
| --- | ---: | ---: |
| Mean of two launches | 327.771 ms | 1.712 ms |
| Individual launch means | 317.311 / 338.231 ms | 2.958 / 0.467 ms |
| Managed allocation per operation | 577,993,068 B | 221,606 B |

This workload improves 191.4× by the paired means and reduces allocation 99.96%. Timing varies between launches; even the slower candidate launch beats the faster baseline by over 100×. Cold generation, unchanged runs, and genuine body edits remain controls, with no separate speedup claim from their noisy timings.

The benefit requires a reused generator driver. The installed SDK's [Roslyn compiler source](https://github.com/dotnet/dotnet/blob/14fbf8d5271c98133561eb55185fdb05b286f578/src/roslyn/src/Compilers/Core/Portable/CommandLine/CommonCompiler.cs#L735-L758) creates a fresh driver unless its generator-cache feature is enabled; this repository does not enable it. These measurements establish no ordinary MSBuild, full E2E, or mutation speedup.

After integration, the Release build has zero warnings or errors, all 130 parity tests pass, all 159 benchmark methods pass smoke, and both citation gates pass. These checks establish correctness and executability; CI imposes no latency threshold.

## October 14: intent-inference preflight

`IntentInferrer.InferEmits` now checks its existing visible-function population for direct emissions before building binding indexes. With no direct emissions, the propagation map must remain empty. The emitting path retains the same resolution and propagation owners. [IntentInferenceWorkTests](../../src/Trulic.Compiler.Tests/Analysis/IntentInferenceWorkTests.cs) checks the skipped project scans, selective imports, active propagation, cycles, and unresolved targets. Three of its six cases fail against the original owner; all six pass after the change. The focused 45 cases, all 10,907 compiler unit cases, and the candidate checkout's 100 parity cases pass.

| Generator workload, 50 files | Baseline mean | Candidate mean | Time reduction | Allocation reduction |
| --- | ---: | ---: | ---: | ---: |
| Cold generation | 315.192 ms | 250.852 ms | 20.4% | 19.3% |
| One-file body edit | 316.341 ms | 236.788 ms | 25.1% | 19.4% |

These are means of two launches per arm in baseline/candidate/candidate/baseline order, with three measured iterations per launch. Both candidate launches beat both baseline launches. The four runs use the same 2,076 input files apart from the owner and its rebuilt dependencies; repeated arms have identical source and binary hashes. Each run checks both actual child runtimes, the exact two-method population, successful exit, and private process cleanup under a 15-minute limit. The accompanying JSON preserves statistics, input and result hashes, commands, and correctness receipts.

The fixture still has shared function names and no imports. This comparison predates integration with the content-reuse change and establishes no combined speedup, ordinary build, full E2E, or mutation timing.

## October 14: dependency and compilation-stage benchmarks

[SourceGeneratorDependencyBenchmarks](../../src/Trulic.Benchmarks/SourceGeneratorDependencyBenchmarks.cs) adds cold generation, an upstream body edit, and an independent-rule edit over 50 modules with unique function names and explicit imports. Setup pins all 100 generated files, fresh/incremental output equality, 150 function values per image, and every verification-row identity and outcome. The baseline has 50 Verified rows; the upstream edit has 48 Failed and two Verified rows; the independent edit has one Failed and 49 Verified rows. These deliberate edits leave the original verification expectations in place.

[VerificationRuntimeCompilationBenchmarks](../../src/Trulic.Benchmarks/VerificationRuntimeCompilationBenchmarks.cs) adds fresh C# parsing, fresh compilation and PE emission from pre-parsed trees, and collectible loading plus manifest discovery from a frozen image. It uses the production reference-template policy. Setup validates both named source files and syntax trees, compiles the output, and executes all 50 exact verification rows. The existing combined compilation and full-runner cases remain available.

| Workload | Mean (ms) | Managed allocation (MiB/op) |
| --- | ---: | ---: |
| Dependency corpus: cold generation | 164.8898 | 111.8487 |
| Dependency corpus: shared-policy edit | 104.3685 | 111.3049 |
| Dependency corpus: independent-rule edit | 93.6720 | 110.8972 |
| Fifty-row corpus: C# parsing | 2.6498 | 0.7578 |
| Fifty-row corpus: fresh binding and PE emission | 58.8039 | 3.9149 |
| Fifty-row corpus: collectible load and discovery | 1.6611 | 0.0336 |

All six cases finish in 106.169 seconds under a 15-minute limit. Each has one launch and three measured iterations on .NET 10.0.13; all 2,083 input hashes remain unchanged. These are initial baselines on the integrated compiler and generator. The dependency corpus differs from the earlier shared-name fixture; no speedup follows from comparing their times. Independently measured phases cannot be added into a full-runner time.

The six deliberately weakened guard checks fail for missing generated output, unchanged upstream and independent edits, missing phase input, failed compilation, and missing verification manifests. Restored sources pass setup and smoke. After integration, all 10,907 compiler unit cases and 130 parity cases pass with exact identities matching their prior validated populations; the Release build has zero warnings or errors; all 165 benchmark methods in 32 classes and both citation gates pass.

The complete E2E suite with the CI coverage collector remains a measurement gap. The independent-module scaling benchmarks below add a project-size baseline. The native policy benchmarks below extend the earlier small mutation fixture to real dogfooded corpora at explicit worker counts. None of these measurements represents ordinary MSBuild or GitHub job wall time.

## October 14: alias E2E reference-template experiment

Reusing Roslyn reference binding across the 4,536 alias rows does not establish a repeatable gain. Baseline/candidate/candidate/baseline wall times are 216.120 / 184.105 / 196.105 / 192.119 seconds; CPU times are 318.594 / 274.094 / 293.703 / 285.438 seconds. The first pair improves, but the second pair regresses in both measures. The candidate remains outside the branch.

Every run passes the same 4,536 exact test identities across six 756-row partitions. Six isolation controls and 14 owner guards pass; deliberately reusing the first loaded assembly makes the static-state control fail. Every row still compiles and loads a fresh image. Frozen builds have zero warnings or errors, all 6,821 input hashes stay fixed, and all four private jobs exit successfully and drain under their 15-minute limits. The selected .NET 10.0.13 installation is pinned; loaded runtime module paths were not independently traced. These local runs include no coverage collector and establish no full-suite or CI speedup. The accompanying JSON retains the bounded comparison and receipt hashes.

## October 14: coverage probe strategy

The coverage-only `UseVerifiableInstrumentation=False` experiment changes probe implementation while retaining every inclusion and exclusion rule. [Microsoft documents the probe trade-off](https://github.com/microsoft/codecoverage/blob/main/docs/instrumentation.md#verifiable-instrumentation-probes). The four exploratory runs each pass the same 124 exact cases from two complete E2E classes. Default and candidate mean wall times are both about 14.06 seconds; candidate mean CPU is 2.46% higher. The wrapper polls every two seconds, so the sub-second wall difference supports no speed claim. No workflow or production change is retained.

All 316,008 coverage records retain their identities, denominators, covered and uncovered hit sets, and raw line hits. One candidate run differs in branch fractions and summaries; a repeat with the same setting differs too. The full preservation comparison therefore remains unproved. Its comparator passes 21 controls, including 18 negative controls. The collector store and test image are frozen, but the dotnet host, hostfxr, SDK, and shared runtime files are not; the timing remains exploratory. These two-class Windows runs establish no complete E2E, merged coverage gate, or Linux result. The accompanying JSON preserves the scope, comparisons, limitations, and receipt hashes.

## October 14: native policy mutation benchmarks

[Native policy benchmarks](../../src/Trulic.Benchmarks/NativePolicyMutationBenchmarks.cs) add CLI and LSP assessment at one, two, and four workers, plus the single `WorstOf` variant. Their [fixture](../../src/Trulic.Benchmarks/NativePolicyMutationFixture.cs) pins complete source, independently specified mutation identities, baseline rows, all outcomes, row work, reach, denominator membership, and equivalence results. CLI preserves 10 distinguished variants and 49 verification rows plus nine table-reach results; LSP preserves 19 distinguished variants and 19 rows. `WorstOf` preserves one indistinguishable variant over 78 baseline rows and the explicit equivalence refusal. Proof settings are enabled, but these fixtures contain no proof blocks.

| Assessment | One worker (ms) | Two workers (ms) | Four workers (ms) |
| --- | ---: | ---: | ---: |
| Complete CLI policy | 2355.579 | 1853.839 | 1677.590 |
| Complete LSP policy | 2968.819 | 2472.946 | 2065.614 |
| Selected `WorstOf` variant | 624.349 | — | — |

These initial Windows means use one launch and three measured invocations per case. All seven cases finish in 162.204 seconds under a 15-minute limit. Variation is substantial; the observed roughly 1.4× four-worker ratios establish no code-change, Linux CI, or full-mutation speedup. Baseline verification and startup are excluded; exact ledger validation remains inside measurement. A separate warm control puts that validation below 1% of serial assessment time. Allocation is process-wide managed bytes, not native allocation or retained heap; the JSON preserves the full statistics.

All 2,716 source and local-image input hashes remain fixed, and all seven child headers report .NET 10.0.13. The installed host, hostfxr, SDK, and shared runtime files were not hash-frozen. Zero-case and duplicate-job attempts are excluded and retained as rejected evidence. The private offline build override leaves repository audit settings unchanged.

Removing the exact ledger comparison makes its permanent negative controls fail. Restored sources pass all seven cases. After integration, the Release build has zero warnings or errors, all 172 methods in 35 classes pass smoke in 46.069 seconds, and both citation checks pass. Smoke checks execution and does not impose a performance threshold. The stale workflow population comment now cites the benchmark guards instead of repeating a count.

## October 14: allocation ownership for a dependency edit

A private EventPipe capture profiles 16 invocations of `UnrelatedLeafBodyEdit_50DependencyModules` after four warmups. It uses the frozen benchmark, compiler, and generator images from the dependency baseline. All 16 marker ranges close; no events are lost; all 17,593 in-operation allocation samples have resolved owners. Setup and outside-range allocation remain excluded and separately counted.

| Owner | Sampled allocation weight per operation (MiB) |
| --- | ---: |
| Semantic analysis | 49.375 |
| C# emission | 31.738 |
| Manifest emission | 26.979 |
| Logic hashing | 3.348 |

These sampled weights rank allocation owners, not exact percentages or elapsed costs. Parsing contributes little in this edit workload. The sampled total is 117.239 MB per operation; the matched unprofiled control allocates 117.433 MB. Their close agreement passes a coarse sampling check, not a statistical confidence test. Nested analysis and variant-domain stacks overlap these owner totals and must not be added to them.

The trace directs the next experiment toward repeated analysis construction during emission. It does not establish that sharing analysis across different source scopes or rewritten trees is safe. The accompanying JSON records caller routes, complete sample accounting, runtime images, input hashes, and receipt hashes.

The host and child report .NET 10.0.13. All 4,448 frozen inputs include the installed host, hostfxr, SDK, shared runtime, and private images. The capture, control, and decoder exit successfully and drain their private process jobs. The private host build retains eight dependency-version warnings. This one-off investigation is not a CI performance assertion and establishes no ordinary build, full E2E, mutation, or Linux CI speedup.

## October 14: emitter analysis reuse rejected

Passing the emitter's pre-rewrite analysis into UFCS removes one duplicate full analysis. Four opposite-order runs reduce allocation by about 2.3 MB per operation, but establish no repeatable latency improvement. The candidate stays outside this branch.

| Generator workload | Baseline mean (ms) | Candidate mean (ms) |
| --- | ---: | ---: |
| Cold, 50 dependency modules | 55.154 | 56.519 |
| Upstream body edit | 57.134 | 56.049 |
| Unrelated leaf body edit | 55.761 | 56.046 |

Each arm uses three warmups and five measured iterations of eight invocations. The comparison retains every raw measured iteration. Strong within-arm warm-up drift exceeds the small differences. All 300 named generated sources match; twelve focused private cases pass, and three deliberate mechanism changes trigger their expected failures. These checks are investigation evidence, not retained CI assertions.

All twelve benchmark children exit zero on .NET 10.0.13, and every private job drains. The second candidate controller exits one after workload completion because its guard mistakes BDN's filtered sample count for missing iterations; its complete raw measurements remain available. Frozen source, package, image, SDK, and runtime input checks pass, but the generated child-image byte closure is incomplete. No broad test suite, E2E, coverage, or CI speedup follows from this rejected experiment. The accompanying JSON preserves the raw-summary and receipt hashes.

## October 14: semantic analysis across project sizes

[SemanticScalingBenchmarks](../../src/Trulic.Benchmarks/SemanticScalingBenchmarks.cs) measures analysis of 1, 10, 50, and 200 independent modules. Each module has two Integer functions and four verification rows; every size has zero imports. Setup checks source and AST populations, compiles generated C#, executes all 1,044 rows across the four sizes, and checks an invalid final module. Parsing and those checks remain outside the timed method.

| Modules | Mean analysis time (ms) | Allocated bytes per operation |
| ---: | ---: | ---: |
| 1 | 1.079 | 1,522,176 |
| 10 | 8.791 | 15,561,928 |
| 50 | 42.954 | 86,797,160 |
| 200 | 245.194 | 491,859,288 |

These initial Windows measurements use one warmup and three single-invocation iterations on .NET 10.0.13. All four children exit successfully in 70.104 seconds under a 15-minute limit; all 6,887 frozen source, image, SDK, and runtime inputs remain fixed. Short iterations and substantial warm-up drift limit timing precision. Allocation grows faster than the module population, which motivates the shared project-facts experiment; these measurements alone establish neither its cause nor a speedup.

Deliberately omitting the final invalid module makes setup fail. Restored setup passes. The first attempted negative control used a stale DLL and is excluded. After integration, the Release build has zero warnings or errors, and smoke passes all 176 methods in 36 classes. The permanent setup guards run in CI smoke; timing is one-off evidence, not a CI performance threshold. The JSON retains exact samples, allocations, receipt hashes, and exclusions. Import graphs, full E2E with coverage, and Linux CI remain separate workloads.

## October 15: shared project metadata

Sharing declaration indexes and variant-injection metadata within the rewritten analysis set improves the 200-module workload, but produces mixed results elsewhere. The candidate remains outside production.

| Workload | Baseline mean (ms) | Candidate mean (ms) |
| --- | ---: | ---: |
| Analysis: 1 module | 0.850 | 0.861 |
| Analysis: 10 modules | 7.904 | 7.931 |
| Analysis: 50 modules | 40.627 | 42.491 |
| Analysis: 200 modules | 193.366 | 165.632 |
| Generator: cold, 50 dependency modules | 49.643 | 48.149 |
| Generator: upstream body edit | 47.285 | 46.851 |
| Generator: independent body edit | 46.491 | 47.334 |

The 200-module case improves in both pairs, by 17.13% and 11.06%, with 3.93% less managed allocation. Smaller and edit workloads show no general repeatable latency benefit. Every arm uses twelve warmups and five measured iterations of eight invocations; all 140 raw measurements remain included. Between-process drift and small-project variation remain material.

All 300 named generated outputs match. Twelve focused checks pass; restoring the original owner triggers four expected failures, and five targeted negative controls fail before restoration passes again. All 28 benchmark children and four controllers exit zero on .NET 10.0.13, within 15-minute limits, with no owned processes left. Frozen sources, images, packages, toolchain files, and generated child outputs are preserved in the [local comparison](../../artifacts/perf-goal-20261013/project-facts-validation/bdn-runs/project-facts-abba-v1-abba.json). These one-off checks establish no full-suite, mutation, or CI gain; the JSON records their scope and limitations.

## October 15: native mutation compilation sharing

A private prototype shares one Roslyn compilation across eligible mutation bodies while the existing runner retains its gates. Full assessment includes preparation, repeated analysis and emission, qualification, compilation, and fresh collectible execution. The candidate remains outside production.

| Workload | Forward original / packed (ms) | Reverse original / packed (ms) | Speedup, forward / reverse |
| --- | ---: | ---: | ---: |
| CLI: 10 variants | 1827.507 / 783.392 | 1767.431 / 740.430 | 2.33× / 2.39× |
| LSP: 19 variants | 2794.841 / 747.330 | 2493.155 / 820.210 | 3.74× / 3.04× |
| `WorstOf`: one variant | 400.835 / 446.808 | 379.310 / 454.514 | 0.90× / 0.83× |

The paired controllers use twelve warmups and five measured single invocations per case. An explicit orderer reverses actual execution; all 60 raw observations remain included. CLI and LSP improve in both orders. Packing one `WorstOf` variant regresses, and its original observations remain noisy. Managed allocation increases by about 55%, 31%, and 129%, respectively.

The independent catalogs, complete ledgers, reports, manifests, logic hashes, results, traces, and branch paths match. Ten controls pass per corpus, including independent compile-failure fallback and fresh collectible contexts. These fixtures contain no proof blocks; enabled proof settings therefore establish no nonempty proof workload. In-flight cancellation, disposal, and mixed fallback populations remain promotion requirements.

The valid initial pass uses one warmup and three measurements; its drift limits interpretation. Paired passes finish in 205.227 and 202.786 seconds. All eighteen valid benchmark children report .NET 10.0.13, all three controllers exit zero, and their private jobs drain under 15-minute limits. Frozen inputs and 251 generated child files per pass are preserved in the [local evidence](../../artifacts/perf-goal-20261013/native-schemata-next/artifacts/native-schemata/runs/native-confirm-reverse-v1/timing-validation.json). Two zero-workload setup attempts remain excluded. The JSON retains raw observations, allocations, hashes, and limits. This one-off result establishes no full-suite or Linux CI gain.

## October 15: lazy construction of diagnostic analysis owners

The retained change defers two per-module analyses until their existing diagnostic paths need binding. Bytes preserves its lower-tier owner; Boundary preserves its full-tier owner. Each invocation constructs a fresh owner at most once per module. The production change is limited to these two analyzers.

| Workload | Baseline mean (ms) | Candidate mean (ms) | Paired time reductions | Managed allocation reduction |
| --- | ---: | ---: | ---: | ---: |
| Analysis: 1 module | 0.838 | 0.875 | 5.58% / -15.63% | 4.49% |
| Analysis: 10 modules | 8.473 | 7.642 | 7.96% / 11.64% | 4.85% |
| Analysis: 50 modules | 45.401 | 40.754 | 15.68% / 5.03% | 5.98% |
| Analysis: 200 modules | 199.483 | 186.384 | 3.90% / 9.09% | 8.35% |
| Generator: cold, 50 modules | 47.782 | 52.130 | -21.73% / 2.76% | 4.43% |
| Generator: upstream body edit | 48.928 | 48.302 | 5.97% / -3.85% | 4.48% |
| Generator: independent body edit | 47.823 | 48.460 | -10.62% / 7.41% | 4.28% |

The opposite-order pairs improve analysis at 10, 50, and 200 modules. One-module and generator timings remain mixed; negative reductions denote regressions. All seven workloads allocate less. Each arm uses twelve warmups and five measured iterations of eight invocations. All 140 positive raw measurements remain included; this result establishes no broad generator, full-suite, mutation, or Linux CI gain.

Eight new and 27 existing focused checks pass. Restoring eager construction makes both no-work checks fail; two diagnostic mutations each trigger the expected single failure. Restored complete populations pass again. All 300 named generated outputs match. The eight [LazyAnalysisBuildTests](../../src/Trulic.Compiler.Tests/Analysis/LazyAnalysisBuildTests.cs) run in compiler-unit CI; deliberate source mutations remain private investigation controls.

All 28 benchmark children and four controllers exit zero on .NET 10.0.13; their private jobs drain without descendant termination. Complete source, package, parent-image, host, SDK, and runtime inputs remain fixed. Actual generated child source and image closures are retained separately. The [local summary](../../artifacts/perf-goal-20261013/lazy-analysis-validation/summary-v2.json) and accompanying JSON preserve exact raw samples, file hashes, manifests, command specifications, receipts, and child-image provenance.

The first timing attempt is excluded: strict validation detects nine assets files whose package and config root paths change during restore. Preserved before/after files isolate that drift; every other frozen input remains fixed. A refreshed baseline preflight and new freezes precede the accepted comparison; no timing guard is weakened. Earlier build and fixture failures also remain recorded.

The seven BDN fixtures contain functions only, so Boundary takes its no-governed-type path. Fresh full-unit catalogs preserve all 10,907 baseline runtime rows and add exactly eight controls; all 10,915 candidate rows pass. Both catalogs independently enumerate the six deferred theory providers. Each TRX validator rejects six malformed controls, including wrong definition and execution-entry links.

The type-rich check runs the original 756 LocalBody alias rows through xUnit in both arms. All 3,024 invocations pass with equal typed arguments and raw xUnit IDs, complete identity and outcome checks, and frozen inputs per arm. This includes each original compile, load, assertion, and unload. The opposite-order wall reductions are 0.96% and 3.79%; these small observations establish no settled full-suite gain.

| E2E arm | Wall (s) | CPU (s) | Peak process RSS (bytes) | Sampled tree RSS (bytes) |
| --- | ---: | ---: | ---: | ---: |
| 1: baseline | 50.014 | 57.078 | 644,870,144 | 845,705,216 |
| 2: candidate | 49.535 | 56.609 | 632,655,872 | 838,684,672 |
| 3: candidate | 49.593 | 55.516 | 630,996,992 | 841,060,352 |
| 4: baseline | 51.548 | 59.000 | 662,380,544 | 877,428,736 |

All unit and E2E jobs exit zero on .NET 10.0.13 and drain without timeout or descendant termination. Builds report zero warnings or errors; RSS is sampled every two seconds. A rejected E2E preflight starts no managed workload: a relative manifest path fails before job creation. Resolving that controller path precedes the accepted run, with prepared images unchanged.

A complete 2,456-file source comparison proves the tested candidate equals the three-file integration on the working branch, with exact focused source hashes. The measured analysis gains and correctness checks support retention. The [full-unit summary](../../artifacts/perf-goal-20261013/lazy-analysis-fullunit-validation/full-unit-runs/lazy-fullunit-v1-summary.json), [type-rich comparison](../../artifacts/perf-goal-20261013/lazy-analysis-e2e-validation/runs/lazy-e2e-abba-v2-summary.json), and accompanying JSON preserve exact manifests, images, receipts, negative controls, and hashes. No full-unit timing, mutation, or Linux CI gain is inferred.

Focused cold confirmation preserves the original mixed result above. A separate cold-only ABBA uses the unchanged fixture, twelve warmups, and ten raw iterations of sixteen invocations. Original means are 48.846 and 47.770 ms; retained means are 46.656 and 45.307 ms. Both pairs favor the retained code by 4.48% and 5.16%, with 4.10% and 4.44% less managed allocation. All 40 raw samples remain included.

This bounded follow-up shows no consistent cold regression; it establishes neither the cause of the earlier slowdown nor a broader generator gain. All 300 named sources match, frozen inputs remain fixed, and all four children exit zero on .NET 10.0.13 with drained private jobs. The [separate confirmation](../../artifacts/perf-goal-20261013/lazy-cold-confirmation-validation/summary-v1.json) preserves raw samples, actual child-image closures, and provenance hashes. The original 140 measurements remain unchanged.

## October 15: bound-site let snapshots

A direct dictionary loop replaces LINQ filtering and copying for each selected `BoundSite.Lets` snapshot. It preserves ordinal keys, filtered bindings, fresh snapshots, and initializer identities. The allocation win passes integration validation.

| Whole `BoundSites.Collect` workload | Baseline bytes/op | Candidate bytes/op | Reduction |
| --- | ---: | ---: | ---: |
| 64 identifier sites, no lets | 119,488 | 108,176 | 9.47% |
| 32 annotated Integer lets, 33 identifier sites | 512,592 | 505,968 | 1.29% |

Both allocation counts repeat exactly in the longer opposite-order comparison. Two four-arm comparisons use 512 and 8,192 invocations, ten warmups, and five raw iterations per case. All 80 raw observations remain included. Every paired timing direction favors the candidate, but reverse-pair differences remain within observed variation; no stable latency percentage is claimed.

The complete captures match. Four correctness checks run through original, candidate, unfiltered, live-map, and restored stages with exact expected outcomes. The two negative controls expose filtering and snapshot defects. Unchanged control sources and validators justify reuse after BDN-only harness corrections. All benchmark children report .NET 10.0.13; controller and child processes exit zero, and private jobs drain.

The [local proof](../../artifacts/perf-goal-20261013/bound-sites-snapshot-next/artifacts/bound-sites-snapshot-validation/micro-final-evidence.json) retains sources, raw samples, exact populations, inputs, receipts, actual child images, generated closures, and failed preparation attempts. Integration passes all 61 affected binder tests, the independently counted 37-class/178-method normal benchmark smoke, two listed cases, and two actual .NET 10.0.13 benchmark children. Shortened collection triggers the intended setup failure before clean restoration. The [integration proof](../../artifacts/perf-goal-20261013/bound-sites-snapshot-permanent-stage/integration-runs/main-actual-resume-v1/summary.json) pins sources, receipts, and generated executable closures. An initial actual-case run is excluded for nine asset-file input changes; matched priming and a fresh freeze produce a stable rerun. These one-off measurements establish no overall compiler, E2E, mutation, or Linux CI gain.

## October 15: inferred primitive type reuse

A private per-owner cache reuses nongeneric built-in types by ordinal name and source-location object identity. The candidate is rejected: a single walk regresses in both pairs, and eight-walk timing does not repeat.

| Fresh-owner workload | Original / candidate, forward (µs) | Original / candidate, reverse (µs) | Paired time reductions |
| --- | ---: | ---: | ---: |
| One walk: 32 inferred lets, 33 identifier sites | 178.246 / 182.558 | 165.218 / 191.907 | -2.42% / -16.15% |
| Eight walks over the same module | 1342.591 / 1267.925 | 1184.622 / 1318.700 | 5.56% / -11.32% |

Each measured operation constructs a fresh analysis owner. One-walk managed allocation increases by 0.99% and 0.55%; eight-walk allocation falls by about 2.02% in both pairs. Four opposite-order arms use ten warmups and five raw iterations of 1,024 invocations. All 40 raw observations remain included. The conditional whole-semantic comparison is not run.

Eight private controls pass on the candidate and restoration. Original code triggers two intended identity failures; four targeted mutations trigger exactly one, one, one, and two failures. Complete snapshot captures match. Initial controls with a missing-verification fixture and a network-dependent Z3 preparation failure remain excluded; corrected controls and checksum-pinned local acquisition precede timing.

All eight benchmark children report .NET 10.0.13 and exit zero. Private jobs drain without timeout or descendant termination; successful builds report zero warnings. Source, package, parent-image, host, SDK, and runtime inputs remain fixed, with actual generated child closures preserved. The [local summary](../../artifacts/perf-goal-20261013/primitive-type-reuse-next/artifacts/primitive-type-reuse-validation/summary-micro-v1.json) retains exact raw observations, manifests, source hashes, and all 51 receipt hashes. No production, test, or benchmark files are retained from this experiment, and no overall compiler or CI gain is inferred.

## October 15: semantic analysis owner handoff

The retained change passes the existing per-run analysis owners to Taint and IntegerRange instead of rebuilding them. Each owner set keeps an immutable ordered module snapshot and rejects foreign module instances. This change adds no cross-edit cache.

| Workload | Paired time reductions | Paired managed allocation reductions |
| --- | ---: | ---: |
| Analysis: 1 independent module | -11.42% / -1.27% | 4.00% / 4.06% |
| Analysis: 10 independent modules | 2.55% / -0.46% | 4.40% / 4.32% |
| Analysis: 50 independent modules | -0.39% / -4.01% | 5.56% / 5.47% |
| Analysis: 200 independent modules | 16.71% / 14.04% | 8.72% / 8.73% |
| Generator: cold, 50 dependency modules | 4.97% / 10.90% | 5.00% / 4.95% |
| Generator: upstream body edit | -7.14% / 6.52% | 4.71% / 4.38% |
| Generator: independent body edit | 13.53% / 4.53% | 4.71% / 4.93% |

All seven cases allocate less in both pairs. The 200-module case improves by 16.71% and 14.04%; smaller and edit timings remain mixed, including regressions. Four opposite-order arms use twelve warmups and five measured iterations of eight invocations. All 140 raw measurements remain included. All 300 named generated outputs match. The [measurement summary](../../artifacts/perf-goal-20261013/semantic-owner-lazy-validation/owners-result-summary.json) pins the exact seven methods, raw means, allocations, receipts, and full raw reports.

Thirteen new and 1,084 existing focused rows pass before and after four deliberate faults produce exactly seven intended failures. The Range and Taint controls reach full-pipeline diagnostic assertions; they do not isolate construction reuse. Independent complete catalogs preserve all 10,917 baseline unit rows and add exactly thirteen; all 10,930 candidate rows pass. Both TRX validators reject six malformed controls. The [main integration proof](../../artifacts/perf-goal-20261013/semantic-owner-lazy-validation/root-integration-proof.json) confirms the five source pins, all 10,930 rows, exact identities and outcomes, and unchanged frozen inputs.

The clean E2E ABBA passes all 3,024 original LocalBody invocations with equal typed arguments and raw IDs, using each arm’s own complete payload. Wall times are 49.108 / 49.282 / 49.400 / 52.186 seconds; paired reductions of -0.36% and 5.34% establish no repeatable slice latency gain. The original two-arm attempt remains excluded because an independent audit overlaps its first arm. All accepted jobs exit zero on .NET 10.0.13 and drain. Actual generated child source, projects, dependencies, runtime configuration, and executable closures are preserved; these are on-disk execution evidence, not in-process managed loaded-image observations. The [broader proof](../../artifacts/perf-goal-20261013/semantic-owner-lazy-validation/broader-final-proof.json) retains population checks, negative controls, exclusions, and exact hashes. These one-off results establish no general compiler, full-suite, mutation, or Linux CI gain.

## October 15: native mutation refinement checks

Private refinements cover preparation clocks, caller cancellation and drain, indexed analysis, and sparse hash selection. The [independent control audit](../../artifacts/perf-goal-20261013/native-refinement-validation/root-control-audit.json) validates 312 rows: 305 pass and seven fail at intended RED assertions. Frozen controller compatibility preserves the earlier controls; the clock-only prerequisite passes all 69 rows. Only clock separation is timed here.

| Scenario | Forward original / prepared (ms) | Reverse original / prepared (ms) | Speedup, forward / reverse |
| --- | ---: | ---: | ---: |
| 4 covered variants, degree 4 | 77.483 / 90.038 | 77.537 / 128.676 | 0.86× / 0.60× |
| 4 covered variants, degree 20 | 70.461 / 97.182 | 81.924 / 99.039 | 0.73× / 0.83× |
| 8 covered variants, degree 4 | 209.413 / 137.813 | 167.942 / 141.330 | 1.52× / 1.19× |
| 8 covered variants, degree 20 | 143.192 / 147.134 | 133.930 / 152.957 | 0.97× / 0.88× |
| 8 uncovered variants, degree 4 | 17.801 / 17.444 | 19.447 / 19.220 | 1.02× / 1.01× |
| 8 uncovered variants, degree 20 | 19.850 / 18.071 | 17.930 / 17.259 | 1.10× / 1.04× |

Do not promote the clock-only candidate. Four covered variants regress at both degree 4 and the observed default degree of 20; eight covered variants also regress at the default. Eight at degree 4 improve by 34.19% and 15.85%, with order drift and 3.60% / 3.92% more managed allocation. Small uncovered differences establish no general gain. The accompanying JSON records exact means, allocations, speedups, and coefficients of variation.

Both orders use twelve warmups and five raw iterations of four invocations. All 24 children exit zero on .NET 10.0.13, all 120 raw samples remain included, and owned jobs drain. The [independent timing audit](../../artifacts/perf-goal-20261013/native-refinement-validation/root-clock-timing-audit.json) validates frozen inputs and actual child closures. A display-label collision rejects the initial validator, not the workload: full names, child arguments, and setup markers subsequently validate the unchanged 60 forward samples. Reports and failed validation evidence remain preserved. These synthetic Windows measurements establish no whole-CLI, LSP, current full-suite, mutation-gate, or Linux CI gain.

## October 15: immutable empty Lets snapshots

The candidate reuses an immutable ordinal dictionary when a selected `BoundSite.Lets` snapshot is empty; nonempty snapshots retain their existing copies. The stable allocation reduction is retained and passes full main validation. Opposite-order timing is mixed, so these measurements establish no repeatable latency, CPU, or full-suite gain.

| Whole `BoundSites.Collect` workload | Baseline bytes/op | Candidate bytes/op | Allocation reduction | Paired time reductions |
| --- | ---: | ---: | ---: | ---: |
| 64 identifier sites, no lets | 108,176 | 103,056 | 4.7330% | -0.1285% / 7.6448% |
| 32 annotated Integer lets, 33 identifier sites | 505,968 | 505,888 | 0.0158% | 0.4685% / -1.3845% |

The [control audit](../../artifacts/perf-goal-20261013/bound-sites-empty-retained-next/artifacts/bound-sites-empty-validation/root-controls-audit.json) confirms 54 rows across six stages with exactly 2 / 0 / 2 / 4 / 2 / 0 failures; all six lifecycle checks pass. Earlier v4/v5 validator failures remain preserved and excluded. The [timing audit](../../artifacts/perf-goal-20261013/bound-sites-empty-retained-next/artifacts/bound-sites-empty-validation/root-timing-audit.json) retains all 40 raw samples, eight actual children, and 608 preserved child files with source, input, runtime, receipt, and cleanup checks. Allocation counts repeat exactly in both pairs; the JSON links the raw evidence. The shared main integration check below covers both empty-snapshot changes.

## October 15: immutable empty bound-site metadata

The candidate also reuses immutable ordinal collections for empty `BindingInitializers` and `UntypedCallbacks`. Nonempty copies retain the existing behavior. The allocation improvement is retained alongside EmptyLets and passes main integration validation.

| Whole `BoundSites.Collect` workload | EmptyLets-only bytes/op | Candidate bytes/op | Allocation reduction | Paired time reductions |
| --- | ---: | ---: | ---: | ---: |
| 64 identifier sites, no lets | 103,056 | 93,840 | 8.9427% | 13.5007% / 13.0852% |
| 32 annotated Integer lets, 33 identifier sites | 505,888 | 503,696 | 0.4333% | -1.7051% / -0.4679% |

The typed workload takes 1.08% longer in the pooled raw observations, with slower means in both pairs. Empty workload timing favors the candidate, but its pooled raw coefficients of variation are 18.53% and 20.27%. These observations support no broad latency or CPU claim. Both allocation counts repeat exactly in both pairs and the independent 256-operation allocation checks.

The [control audit](../../artifacts/perf-goal-20261013/bound-sites-empty-metadata-next/artifacts/bound-sites-empty-metadata-validation/root-controls-audit-v2.json) confirms 64 rows: 26 full candidate facts pass before and after, six new baseline facts fail exactly four times, and six targeted faults each fail the intended fact. Complete snapshot captures match byte for byte. The initial v1 candidate run remains preserved and excluded: an invalid uppercase initializer fixture produces 25 passes and one ParseException. The corrected fixture changes only `Item` to `iTem` in its initializer and exact key/node ledger; its `ITEM` negative lookup and existing callback case remain unchanged.

Four opposite-order arms use 8,192 invocations, ten warmups, and five raw iterations per case. All 40 raw samples remain included in the accompanying JSON. The [timing audit](../../artifacts/perf-goal-20261013/bound-sites-empty-metadata-next/artifacts/bound-sites-empty-metadata-validation/root-timing-audit-v2.json) and [raw summary](../../artifacts/perf-goal-20261013/bound-sites-empty-metadata-next/artifacts/bound-sites-empty-metadata-validation/runs/metadata-abba-v2-abba.json) preserve eight actual .NET 10.0.13 children, exact reports, closures, source/input pins, and clean receipts. All 16 commands exit zero and their owned jobs drain without timeout or cleanup. No full-suite, mutation, or Linux CI speedup is inferred.

The [main integration proof](../../artifacts/perf-goal-20261013/empty-snapshot-main-validation/integration-proof.json) confirms the exact measured sources, all 10,930 existing compiler-unit rows plus eleven new facts, and the normal 37-class/178-method benchmark smoke. Both owned jobs exit zero and drain without cleanup. These are functional checks, not timing comparisons.

## October 19: cold native mutation refinement rejected

The clock/indexed candidate regresses against pristine production `f3a906a12031293a23bd0436982ce5ddae808ee5`. Eight fresh assessments use separate complete builds, default degree 20, and original/candidate/candidate/original order per workload. Each clock includes startup, configuration, baseline construction, preparation, assessment, complete validation, image hashes, and output.

| Workload | Pristine mean, seconds | Candidate mean, seconds | Paired wall regressions |
| --- | ---: | ---: | ---: |
| CLI, 10 variants | 3.5830 | 4.3265 | 20.46% / 21.04% |
| LSP, 19 variants | 3.6023 | 3.9869 | 17.40% / 3.83% |

Reject default latency promotion. CPU and managed allocations decrease, but both opposite-order pairs take longer. The [complete validation](../../artifacts/perf-goal-20261013/native-refinement-validation/runs/cold-default-clock-indexed-v1/cold-default/cold-validation.json) preserves all eight raw samples, exact catalogs, baselines, outcomes, manifests, execution fragments, loaded image hashes, and clean receipts. CLI retains 49 oracle rows, 58 baseline results, and 490 manifest entries; LSP retains 19/19/361. All sixteen owned processes drain without timeout or forced cleanup; candidate sources are restored.

Two validator corrections preserve every sample: a fresh assessment can own SMT workers, and CLI/LSP load different support assemblies. Complete loaded closures match within each identical case. The CLI worker attribution follows source; descendant command/runtime markers were not captured.

The earlier [warmed comparison](../../artifacts/perf-goal-20261013/native-refinement-validation/runs/real-default-clock-indexed-v1/root-real-default-audit.json) retains all forty samples. LSP improves by 16.1–36.3%, while CLI changes direction. Those routes share a modified executor image and exclude startup/baseline construction; they do not measure pristine production against the complete candidate.

These one-off Windows measurements use SDK/runtime 10.0.400/10.0.13. The adapter excludes Spectre parsing/rendering and does not flush OS caches. Managed bytes exclude startup, image/output allocation, native allocation, and SMT children. No larger-population or Linux CI gain is established; CI does not assert these timings.

## October 19: emission binding fusion rejected

The private candidate shares one bound-site snapshot across four emission projections. Reject fusion: latency gains do not repeat, and the independent body edit regresses in both pairs. The 7.01% direct-emission allocation reduction does not justify the added snapshot and owner complexity.

| Workload | Original / candidate, forward (ms) | Original / candidate, reverse (ms) | Paired time reductions | Paired allocation reductions |
| --- | ---: | ---: | ---: | ---: |
| Direct emission: Shared | 3.01985 / 2.79757 | 2.49114 / 2.68928 | 7.36% / -7.95% | 7.01% / 7.01% |
| Generator: cold, 50 dependency modules | 45.59591 / 45.76143 | 46.44491 / 48.32464 | -0.36% / -4.05% | 0.42% / 0.49% |
| Generator: upstream body edit | 43.97319 / 46.38625 | 45.74098 / 43.22214 | -5.49% / 5.51% | 0.74% / 0.46% |
| Generator: independent body edit | 44.67392 / 46.90185 | 42.81499 / 45.36310 | -4.99% / -5.95% | 1.02% / 0.70% |

Negative reductions denote regressions. Four ABBA arms use twelve warmups and five raw iterations of eight invocations. All sixteen benchmark children exit zero on .NET 10.0.13; all eighty raw samples remain included. Frozen inputs remain fixed, and owned jobs drain without timeout or forced cleanup. The [complete comparison](../../artifacts/perf-goal-20261013/emission-binding-fusion-overlay/bdn-runs/fusion-abba-v1-abba.json) preserves raw samples, reports, receipts, runtime identities, and generated child closures.

All 308 named generated sources match byte for byte across the four cases. The [controls](../../artifacts/perf-goal-20261013/emission-binding-fusion-overlay/control-runs/fusion-controls-v3-summary.json) preserve 181 existing rows and add eleven; both complete candidate populations pass before and after seven poisons produce eight intended assertion failures. Earlier test-analyzer, fixture, and capture-expectation failures remain preserved and excluded.

The candidate remains outside main; all private sources and patches remain preserved. These one-off Windows measurements establish no full-suite, mutation, or Linux CI gain. The accompanying JSON records exact paired allocations, all raw observations, source hashes, and evidence paths; CI does not assert these timings.

## October 19: bound-site map capacity

Retain the one-line `BoundSites.CopyMap` capacity argument for its allocation improvement. It initializes the private ordinal dictionary with `source.Count`. Copies retain their existing behavior. Main integration validation also passes.

Two new normal benchmarks parse, analyze, and emit existing fixtures. The parser snapshot has an eight-field checked shape; Orders has four entity fields plus a transition parameter. The existing independent leaf edit remains a regression guard.

| Workload | Original / candidate, forward (ms) | Original / candidate, reverse (ms) | Paired time reductions | Paired allocation reductions |
| --- | ---: | ---: | ---: | ---: |
| Parser snapshot | 2.68333 / 2.07334 | 2.21721 / 2.24566 | 22.73% / -1.28% | 48,618 / 47,288 bytes (1.51% / 1.47%) |
| Orders transitions | 5.55259 / 5.19782 | 4.93091 / 5.43722 | 6.39% / -10.27% | 14,804 / 21,143 bytes (0.17% / 0.24%) |
| Generator: independent body edit | 48.52590 / 47.20732 | 45.61728 / 44.77442 | 2.72% / 1.85% | 153 / 294,838 bytes |

Negative reductions denote regressions. Sensitive-fixture timing changes direction; no repeatable pipeline latency gain is established. The guard has nearly equal allocations in three arms and one lower candidate result; no guard allocation gain is attributed to capacity. Independent 256-operation checks reduce the typed-let workload from 503,696 to 481,264 bytes/op; the empty, binder-only, and unselected controls stay unchanged.

The [functional summary](../../artifacts/perf-goal-20261013/bound-sites-environment-next/artifacts/bound-sites-environment-validation/runs/capacity-functional-v1.json) confirms all 26 independently derived baseline facts and complete snapshot parity. Four fixtures preserve complete outputs, diagnostic sequences, logic hashes, verification-condition descriptors, and cache-free execution traces across 37 rows. This is not an SMT discharge claim. The nine private cache-contract facts are excluded from the capacity-only population.

All 113 named generated sources match byte for byte: six parser files, seven Orders files, and 100 guard files. Four ABBA arms use twelve warmups and five raw iterations of 32 invocations. All twelve children exit zero on .NET 10.0.13; all sixty raw samples remain included. Frozen inputs stay fixed, and private jobs drain without timeout or forced cleanup. The [complete comparison](../../artifacts/perf-goal-20261013/bound-sites-environment-stage/pipeline/bdn-runs/capacity-pipeline-abba-v1-abba.json) and accompanying JSON retain exact pairs, raw observations, source hashes, reports, receipts, and generated child closures.

The complex environment caches remain outside main. Immutable-set and readonly-set variants increase typed-workload allocation. Source review rejects the last-slot variant's recovered-environment sharing contract. The dictionary-cache refinement remains parked after its allocation check; no functional or latency result is claimed for that refinement.

The initial controller compile failure remains preserved and excluded; adding its missing annotations reference precedes accepted preparation. Existing idle IDE build workers remain present. Child-image checks cover on-disk closures and runtime headers, not in-process loaded-image observation. These one-off Windows results establish no full-suite, mutation, larger-population, or Linux CI gain; CI does not assert these timings.

The [main unit validation](../../artifacts/perf-goal-20261013/empty-snapshot-main-validation/capacity-main-unit-v1/validation.json) passes all 10,941 rows: the complete 10,930-row baseline plus eleven empty-snapshot facts. The [normal benchmark smoke](../../artifacts/perf-goal-20261013/empty-snapshot-main-validation/capacity-main-smoke-v2/validation.json) passes all 38 classes and 180 methods, including both new pipeline methods. Both jobs exit zero and drain without timeout or cleanup. Main compiler source matches the measured candidate after UTF-8 BOM removal and LF normalization; the new benchmark bytes match the overlay. The initial smoke input hash raises `PermissionError` before any managed launch; its empty attempt directory remains preserved. These integration checks establish no timing gain.

## October 19: mutation cache hash rewrite reuse

The outcome cache needs both executable and specification hashes. The candidate shares their identical UFCS rewrite, then builds and folds both complete graphs. It retains variant analysis, execution selection, schema refusals, proof work, and cache identity.

Sixteen serial Windows processes compare `91509e5ac6e23f5c98019dcec44733490c140162` with the candidate in opposite orders, under SDK 10.0.400 and .NET 10.0.13 at degree 20. Warm measurements reuse a prepared baseline and populated disk cache in one process, with two warmups and five measurements. These workloads assess the CLI and LSP policy corpora; they do not measure the complete CLI command or a live LSP session. Every assessment matches the original complete native policy ledger and independently derived variant catalog: CLI has ten variants; LSP has nineteen. The 112 assessments retain all 1,624 variant results.

| Warm outcome cache | Original means (ms) | Candidate means (ms) | Paired reductions | Managed allocation reduction |
| --- | --- | --- | --- | --- |
| CLI policy | 127.146 / 120.814 | 114.952 / 110.682 | 9.59% / 8.39% | 4.02% / 4.01% |
| LSP policy | 115.897 / 100.145 | 86.823 / 82.866 | 25.09% / 17.25% | 4.26% / 4.27% |

Fresh-process cold-cache times include baseline construction, assessment, ledger validation, and image hashes. CLI changes from 3.305 / 3.479 seconds to 3.367 / 3.213 seconds; LSP changes from 2.808 / 2.661 to 2.696 / 2.631 seconds. Cold CLI and repeated uncached assessment have mixed directions. These measurements establish no general cold, uncached, full-suite, or Linux CI gain, and do not meet the tenfold goal.

All sixteen comparison jobs exit zero and drain without timeout or cleanup. The [complete comparison](../../artifacts/perf-next-20261019/native-mutation/comparison-v1/comparison.json) retains every raw sample, full ledger, loaded-image hash, input manifest, and process receipt. An initial helper omitted the SMT worker's host configuration; its unchanged baseline guard rejects that attempt before mutation. Complete copied build outputs correct the helper; no ledger changes.

All 166 hash-owner and rewrite-agreement rows pass before and after a paired-selector fault produces exactly three intended failures. All 167 mutation, cache, schema, lifecycle, hash-canonicalization, compilation-isolation, and allocator controls pass. The normal smoke runs 39 classes and 182 methods, including both new policy-cache benchmarks. The [final audit](../../artifacts/perf-next-20261019/native-mutation/final-validation.json) verifies unchanged comparison inputs, exact test populations, and byte-identical measured and final compiler/verification images. It preserves the stale-binary restoration and zero-workload smoke attempts as excluded evidence.
