# Test and mutation performance spike

Date: 2026-10-13. Base: `34b41a82b4f6e3012274482aae6d2886a9302a6a`. Branch: `spike/test-mutation-performance`.

The final combined comparison reduces mean focused Stryker command time from 554.89 to 206.53 seconds, with paired speedups of 2.78x and 2.59x. Each arm uses its own full compiler-unit suite: 10,743 historical IDs and 10,804 final IDs. All 40 mutant outcomes and 522 coverage edges match. The earlier measurements below use different source populations.

The final complete E2E comparison reduces mean command time from 691.915 to 630.078 seconds (8.94%, 1.098x). Each arm passes its own complete suite; the candidate has 104 net additional rows, and the first baseline is retained across a correction gap.

This establishes an improvement for focused mutation runs. It does not establish an order-of-magnitude improvement for the complete compiler sweep. The Stryker changes remain in isolated local branches. The Trulic branch retains the source-index cache. The partition measurements below describe the historical layouts; current grids use `GridPartition` and `GridSample`.

## Method

Windows, .NET SDK 10.0.400, Intel Core i9-13900H, 20 logical processors, 31.7 GiB RAM. E2E samples use fresh processes and prebuilt Release assemblies; the full-suite comparison invokes VSTest directly. Our timed jobs run sequentially. Existing IDE and background processes remain active; available memory fell to 1.30 GiB during one sample. Small wall-clock differences are inconclusive.

Every mutation process has a 1,800-second process-tree limit. No complete compiler mutation sweep is required for this spike. The local evidence directory is [artifacts/performance-spike-20261013](../../artifacts/performance-spike-20261013/). Raw TRX files, logs, commands, exit codes, and test population hashes are local artifacts; a [compact measurement record](2026-10-13-test-mutation-performance.json) accompanies this report.

## Early mutation filtering

Stryker 5.0.0 creates 36,734 mutants across the compiler even when the selected file contains only 40. Its [mutation process](https://github.com/stryker-mutator/stryker-net/blob/6e77a3451bac4793e9c839c3ff4055c1b30ca3af/src/Stryker.Core/Stryker.Core/MutationTest/CsharpMutationProcess.cs) filters mutants after mutation and compilation. Compile-error rollbacks in unselected files therefore dominate this small sample.

The prototype prepends `// Stryker disable all` to the 234 non-target compiler source files in a detached worktree. It removes two existing directives there because they override the disabled set. Target and test source bytes remain identical. Stryker still traverses the source and emits static coverage markers, but avoids injecting ignored mutations into compilation. The main checkout receives no such directives.

All samples use Debug, four workers, Standard mutations, `perTest`, target `Analysis/HostInstantFormats.cs`, and the same 63-test filter described below. The worktree sequence is first prototype, restored unmodified control, then warm prototype repeat.

| Seconds | Original checkout baseline | Worktree control | First prototype | Warm prototype |
| --- | ---: | ---: | ---: | ---: |
| Complete command | 258.16 | 223.36 | 69.23 | 58.29 |
| Startup and build | 33 | 18 | 32 | 18 |
| Initial tests and mutation generation/compilation | 194 | 178 | 16 | 19 |
| Coverage capture | 9 | 5 | 3 | 2 |
| Mutant execution and reporting | 21 | 21 | 18 | 19 |

Phase boundaries come from second-resolution logs and exclude fractional startup overhead. The same-checkout gain is 3.23x against the first prototype and 3.83x against its warm repeat. The warm comparison reduces mutation setup by about 9.37x. Background load and ordered runs still limit precision.

Every run exits zero and reports exactly 29 killed, one survived, eight compile errors, and two ignored target mutants. Thirty mutants execute. Static flags match for all 40 identities, including 31 static mutants. Within the worktree, all 63 complete test records and every mutant's coverage ID multiset also match, including distinct theory cases with shared names. No mutation score, target population, or test count is traded for the gain.

The local [prototype instructions](../../artifacts/performance-spike-20261013/stryker/README.md) preserve the original directive experiment. The final source implementation makes the selection at Stryker's mutation decision, retaining all compilation inputs and static coverage instrumentation. A complete sweep selects those files, so the saving from early exclusion cannot be assumed for it.

The final candidate also materializes executed test IDs once per result and corrects identifier-set algebra. Its frozen source is `0ab06d11756464236f82346a993ecd3c4c19fd90`. Two matched pairs use baseline/candidate/candidate/baseline order, the same target checkout, .NET 10.0.13, and Windows 26300.9711. All 3,484 frozen input hashes remain unchanged.

| Command seconds | Baseline | Candidate |
| --- | ---: | ---: |
| Baseline-first pair | 627.984 | 251.661 |
| Candidate-first pair | 565.389 | 219.410 |
| Mean | 596.686 | 235.536 |

Mean wall time falls 60.53%, sampled CPU 42.06%, peak process RSS 48.04%, and sampled tree RSS 28.88%. Each report retains 194 source files, 40 mutant identities, 31 static mutants, 522 coverage edges, and outcomes of 29 killed, one survived, eight compile errors, and two ignored. Complete test metadata matches the independent 10,745-ID census. Parallel fail-fast can change which tests report a kill; every reported killing ID remains valid.

The [local validation summary](../../artifacts/perf-goal-20261013/root-validation/full-unit-final-summary.json) links the raw measurements and comparisons. This is a combined-change result on one target file. Process sampling can miss short-lived children. A preceding wrapper failure lost its measurements and is excluded. The JSON records these one-off measurements; CI does not assert their timings.

A second bounded correctness check selects 26 parser mutations, including two existing suppression directives, against the same independent 10,745-test inventory. The first baseline reports three timeouts where the candidate reports survivors. Increasing only the unchanged baseline's additional timeout to 180 seconds removes all three differences. The selected identities, outcomes, static flags, coverage, full source/test metadata, and directive reasons then match exactly. The [local parser summary](../../artifacts/perf-goal-20261013/root-validation/parser-selection-generous-summary.json) preserves the discrepancy and follow-up. Debug logs confirm all-test selection and successful session completion, but do not expose every completed test ID. These shared-window runs establish no timing result or whole-project guarantee.

## Final combined focused comparison

The October 19 comparison pins historical Trulic `34b41a82b4f6e3012274482aae6d2886a9302a6a` and final candidate `b57a0ece12aa60658dccf5fd077e370e6d4910c5`, each with its own clean compiler and test images. The candidate also uses the frozen Stryker fork `0ab06d11756464236f82346a993ecd3c4c19fd90`. Debug, four workers, `perTest`, and the same `HostInstantFormats.cs` target remain fixed. This measures the combined changes against the historical source, rather than attributing the result to one optimization.

| Command seconds | Historical baseline | Final candidate |
| --- | ---: | ---: |
| Baseline-first pair | 582.586 | 209.484 |
| Candidate-first pair | 527.191 | 203.586 |
| Mean | 554.888 | 206.535 |

Mean wall time falls **62.78%**, with paired speedups of **2.78x and 2.59x**. Mean job CPU falls 49.49%. Both repeated arms and both reviewed cross-arm comparisons pass. Every report preserves the exact 40 mutant identities, 29 killed/eight compile-error/two ignored/one survived outcomes, 31 static mutants, and 522 coverage edges.

Independent discovery and complete passing censuses reconcile 10,743 IDs/10,880 runtime rows on the baseline and 10,804 IDs/10,941 rows on the candidate. The 61 additions cover 39 methods; no IDs disappear. Six deferred theories retain their 137 extra runtime rows. Each arm rejects eight malformed TRX controls. The reviewed raw metadata keeps all checkout paths and 106 source-location shifts explicit; all common IDs, names, and other metadata match. Full tracked-source pins cover 235 compiler files. Stryker reports 194 paths: 193 exact ignored-source placeholders and the full target source.

The [comparison index](../../artifacts/perf-goal-20261013/final-focused-stryker-validation/runs/final-focused-v2/final-focused-comparison-v2-comparison-index.json) and [measured manifest](../../artifacts/perf-goal-20261013/final-focused-stryker-validation/runs/final-focused-v2/final-focused-abba-v3-measured.json) link the raw reports and owned-process receipts. All four processes exit zero and drain without cleanup or timeout. Parallel fail-fast changes valid killing lists; outcomes and coverage remain exact.

Pauses between arms correct controller-only path, backup-population, and report-placeholder checks. The first two completed measurements remain retained after exact revalidation; they are not rerun or discarded. Earlier preparation and deferred-definition failures remain preserved separately. Every observed target runtime matches frozen .NET 10.0.13 on Windows 26300.9711, but sampling misses short-lived descendants; the receipts expose those gaps. Two pairs on one target establish an observed combined improvement, not a complete mutation-sweep or CI speedup. CI does not assert these timings.

## Source indexing

`WorkflowReaderSurface.SourceOf` previously parsed every compiled project file on every lookup. It now creates one lazy name-to-file index per test host. It retains names and paths, not syntax trees. File population, parser symbols, ambiguous declarations, and unreadable files remain part of the contract.

[ProjectSourceIndexTests](../../src/Trulic.Compiler.Tests.E2E/ProjectSourceIndexTests.cs) protects parse counts, complete population, partial declarations, nested types, records, ambiguity, conditional compilation, unreadable files, and concurrent lookup. The parse-count regression first failed with four reads per file instead of one. Existing reader gates check the real project population.

The same 11 existing tests ran in each sample:

| Measurement | Before | After |
| --- | --- | --- |
| Command seconds, three samples | 17.180, 14.863, 14.323 | 14.364, 24.254, 9.530 |
| Median command seconds | 14.863 | 14.364 |
| Runner-reported execution duration | 8, 9, 9 seconds | 3, 4, 1 seconds |

The repeated parsing is removed and execution becomes shorter, but the command median improves only 3.4% in these noisy samples. Discovery and process startup remain substantial. Per-test durations overlap; they must not be summed as suite wall time.

## Rejected compilation batching

The alias grid keeps all 4,536 original cases. A trial grouped 64 cases into one Roslyn compilation, with independent Trulic analysis and generated namespaces per case. A population assertion checked all cases, including the final partial batch. Compilation and runtime error paths stayed red when injected.

| Configuration | Roslyn compilations | Command seconds | Result |
| --- | --- | --- | --- |
| Original individual cases | 4,536 | 141.626 | 4,536 passed |
| Batches of 64 | 71 | 152.873 | 71 batches passed |
| Same batches, Roslyn concurrent build disabled | 71 | 206.823 | 71 batches passed |

Fewer compilations did not produce a wall-clock gain. Batching also coarsens test selection and stops later assertions within a failed batch. The branch restores the original grid. The rejected patch and helper sources remain in [rejected-batching](../../artifacts/performance-spike-20261013/rejected-batching/). These are single samples under background load, not stable capacity estimates.

## Focused test startup

Six alternating runs selected the same single parse-count test after restoring the original alias grid. Default discovery took 10.012, 6.117, and 6.180 seconds. Deferred theory discovery took 3.594, 2.969, and 3.551 seconds. The median command improved from 6.180 to 3.551 seconds, about 1.74x. Each command exited zero and reported exactly one executed test.

For focused local checks, append `xUnit.PreEnumerateTheories=false` after the `--` separator. Keep `RunConfiguration.TreatNoTestsAsError=true`. This option is not applied to repository defaults or mutation runs, because changing discovered test identities can change coverage selection. [xUnit run settings](https://xunit.net/docs/config-runsettings#preenumeratetheories).

## Stryker coverage modes

Stryker 5.0.0, Debug, four workers, Standard mutations, target `Analysis/HostInstantFormats.cs`. Both configurations select the same 63 tests from the capability-vocabulary, codegen-snapshot, and scalar-literal families. They build the compiler test project and its dependencies, rather than the complete solution.

| Phase in seconds | perTest | perTestInIsolation |
| --- | --- | --- |
| Complete command | 258.16 | 229.40 |
| Before coverage capture, from timestamped log | 227 | 197 |
| Coverage capture | 9 | 17 |
| Mutant execution and reporting | 21 | 15 |

Both commands exit zero. All 40 selected mutant identities and outcomes match: 29 killed, one survived, eight compile errors, and two ignored. Thirty mutants execute. Exact selected test names and compiler/test source hashes match. Static flags and coverage links differ, as expected from the coverage strategy.

The total improves by 1.125x, but the gain occurs before coverage capture. Coverage plus mutation execution takes approximately 30 versus 32 seconds. This single ordered pair does not justify switching the default to isolation, or extrapolating to the full unit suite.

Failed setup attempts are excluded from these timings. The tool environment needed normal Windows SDK/NuGet folder discovery and a process-local Git safe-directory setting. The complete-solution build also reached an unrelated file-access failure; the comparable samples use the same focused project build and elevated launcher.

## Alias collection partitions

The October 14 follow-up splits the original 4,536 alias rows into six route/context classes. Every row retains analysis, emission, a fresh Roslyn compilation, PE stream, generated assembly name, collectible load context, and execution. `IntrinsicReceiverGridTests.TheAliasLoweringCube_HasEveryCell` checks the complete partition; removing one 756-row partition makes it fail.

One baseline-first pair uses two xUnit workers and actual 64-bit .NET 10.0.13 hosts on Windows 26300.9711. Wall time falls from 297.356 to 182.853 seconds (38.51%). CPU rises from 247.859 to 264.203 seconds (6.59%). Peak process RSS falls from 690 to 649 MiB; sampled tree RSS falls from 796 to 779 MiB. Both hosts pass the same exact 4,536 full-argument identities. This pair measures the alias slice. The earlier cap-4 pair changes actual runtime from 10.0.12 to 10.0.13, so it establishes no code speedup.

A candidate-first confirmation runs all 28,750 selected IntrinsicReceiverGridTests and CodeGenCompilationTests rows. Wall time falls from 690.081 to 382.955 seconds (44.51%), and CPU falls from 604.469 to 567.875 seconds (6.05%). Peak process RSS falls from 590 to 460 MiB; sampled tree RSS falls from 772 to 708 MiB. Both hosts pass the same exact identities: 4,536 alias rows, 24,123 other intrinsic rows, and 91 codegen rows. Both use the same adapter, actual 64-bit .NET 10.0.13 runtime, and directly observed Windows 26300.9711 build; frozen input hashes remain unchanged. This single pair measures the selected scope. Its phase windows overlap and do not provide additive phase wall times.

An untimed full-row census finds 4,248 whole source/reference/options fingerprints, with 288 repeated rows. The 29,592 emitted trees contain 7,405 unique exact tree inputs; their 195.2 million source characters contain 15.1 million unique characters. Every row still compiles and executes. These counts support a syntax-tree reuse experiment, but establish no cache speedup or PE-reuse safety. `OwnerReadingTests.NestedTypes_KeepTheirDeclaringTypeIdentity` protects the adjacent nested-name correction; the complete owner, provenance, and partition controls pass 38 tests.

Use `FullyQualifiedName~AnAliasIntrinsic_RunsLikeItsBase` for the partitioned alias rows. The JSON preserves the former class-qualified selector for the historical alias samples.

## Final complete E2E comparison

The October 19 comparison pins historical `34b41a82b4f6e3012274482aae6d2886a9302a6a` and final candidate `20b35e26b3bb46bfa3e10da374bb84e18e388bdc`. Each fresh VSTest process uses its own complete Release source checkout and production payload, two xUnit workers, .NET 10.0.13, and Windows 26300.9711.

| Seconds | Historical baseline | Final candidate |
| --- | ---: | ---: |
| Baseline-first pair, command wall | 711.277 | 631.954 |
| Candidate-first pair, command wall | 672.553 | 628.203 |
| Mean command wall | 691.915 | 630.078 |
| Mean job CPU | 1,066.258 | 1,056.148 |

Mean wall time falls **8.94%** (1.098x); the paired reductions are 11.15% and 6.59%. All 283,440 executed rows pass: 70,808 per baseline and 70,912 per candidate. The complete typed ledger has 70,807 common rows, one baseline-only row, and 105 candidate-only rows. The registry argument `InferEmits, 6` is removed and `InferEmits, 7` is added explicitly. Every complete ID/label population and TRX outcome/counter/link check passes; all seven malformed controls are rejected.

The first baseline remains valid across an excluded candidate with three audit failures. Two false artifact citations and the acquisition-site count are corrected without a production-code change. Its full source/image closure, result population, and seven negative controls are revalidated before the remaining candidate/candidate/baseline commands. This is not an uninterrupted ABBA session.

All accepted processes exit zero and drain without cleanup or timeout. Each retains the 29-minute test, 29m30s job, and 30-minute outer limits. The [accepted summary](../../artifacts/perf-goal-20261013/final-e2e-own-payload-validation/runs/final-all-keepers-fixed-v1-summary.json) links every receipt and TRX; the [independent validation](../../artifacts/perf-goal-20261013/root-validation/final-e2e-independent-validation.json) checks the four complete results. Different own suites, the retained-baseline gap, and two pairs on one Windows machine limit attribution. These local runs use no coverage collector and do not predict Linux CI; CI does not assert their timings.

## Earlier full E2E harness comparison

Four complete runs use baseline/candidate/candidate/baseline order, two xUnit workers, .NET 10.0.13, and Windows 26300.9711. Every run exits zero and passes all 70,882 cases from 70,876 independently discovered identities across 200 classes. Exact identities, serialized labels, multiplicities, and TRX counters match. All 3,559 frozen inputs and the supplemental file populations remain unchanged.

The baseline reconstructs repeated source indexing and the single intrinsic collection on current source. The candidate retains source-index reuse and six independent alias collections. Both arms use the same current production dependencies. Syntax-tree and member-map caches are off. The harness changes preserve each case's original work and assertions.

| Command seconds | Baseline | Candidate |
| --- | ---: | ---: |
| Baseline-first pair | 1,314.105 | 806.443 |
| Candidate-first pair | 930.687 | 889.660 |
| Mean | 1,122.396 | 848.052 |

Mean wall time falls **24.44%**, from **18m42s to 14m08s** (1.32x). CPU falls 9.58%; mean peak process RSS rises 2.58%, and sampled tree RSS rises 2.50%. The paired wall gains differ substantially: 38.63% and 4.41%. Fresh xUnit collection order and service costs vary, so two samples per arm establish an observed improvement, not a stable speedup factor.

Each run has a 29-minute test timeout, a 29m30s owned-process limit, and a 30-minute outer limit. All four finish without a timeout. These are plain local Windows runs without coverage collection; they do not predict the GitHub Linux coverage job. The [local full-suite summary](../../artifacts/perf-goal-20261013/full-e2e-v2/full-suite-abba-summary.json) preserves every run, population check, and class-duration comparison. This measures the two test-harness mechanisms together, not every change in the spike; CI does not assert these timings.

## Coverage checks

Two coverage comparisons use complete classes, each in uncollected/collected/collected/uncollected order. The 91-row compilation-diagnostics class averages 10.067/14.066 seconds without/with collection. The 33-row fresh-load class averages 9.079/12.067 seconds. All 496 executed rows pass, and repeated coverage denominators match. Startup and two-second completion polling materially affect these short commands; their percentages do not predict the full E2E or GitHub job. No coverage configuration or exclusion changes are retained. The [local coverage receipt](../../artifacts/perf-goal-20261013/coverage-strata-v3/timing-both/abba-analysis.json) records the complete scope and limitations. These are one-off measurements, not CI timing assertions.

## Historical list-slot collection split

The measured split moves 2,240 list-slot grid rows into four collections of 640/640/480/480 rows. The other 712 parent rows stay intact. Each executable cell keeps its analysis, emission, compilation, fresh assembly, and execution. The measured `ListSlotElementGridTests.TheGrid_CrossesEveryAxis` compares every runner-selected full-argument row with the original cube. Counterfactual checks demonstrate failures for missing or duplicate partitions and invalid test declarations. Current grids use the shared partition and sample policies; `GridPartitionTests.TheParts_RunEachRowOfTheProviderOnce` checks the selected rows.

Four runs use baseline/candidate/candidate/baseline order, two xUnit workers, Release, .NET 10.0.13, and Windows 26300.9711. Each exits zero and passes exactly 2,952 cases; identities, serialized labels, definitions, counters, and all 6,545 frozen inputs match the accepted comparison. Mean wall time falls **243.191 to 159.160 seconds (34.55%)**, with paired reductions of 39.63% and 30.29%. CPU rises 23.08%, peak process RSS rises 1.73%, and sampled tree RSS rises 1.33%. This measures the affected group separately from the full-suite result above; it establishes no additional whole-suite or GitHub speedup.

A separate collectible-loading variant runs all 3,150 cases in its three affected classes. Its four runs preserve exact output, but mean wall time rises 5.66% and CPU rises 6.22%. Peak process RSS falls 14.08%, and sampled tree RSS falls 12.70%. The speed spike rejects this variant despite its memory benefit. The [eight-run summary](../../artifacts/perf-goal-20261013/list-slot-eight-run-summary.json) preserves both experiments and lifecycle evidence. All runs finish within their time limits. CI does not assert these timings.

## Separate executor experiment

The specialized grid executor lives on [its own branch](https://github.com/trulic/trulic/tree/spike/custom-e2e-executor), tracked by [#1201](https://github.com/trulic/trulic/issues/1201). It is outside this performance spike. Repository tests retain the current xUnit framework; see [ADR-0025](../adr/0025-test-surface-on-microsoft-testing-platform.md#consequences).

## E2E body allocation profile

A private direct host runs the unchanged 756-row local alias theory with fresh instances and the original typed arguments. Control and profile both pass every original identity, raw xUnit ID, argument, and outcome. The frozen E2E image, loaded compiler/Roslyn images, and actual .NET 10.0.13 runtime match. The collector stops and drains the trace while the host remains alive; no events are lost. Both owned process jobs drain after wrapper cleanup.

The single control/profile pair takes 45.252/45.990 command seconds and 50.422/54.625 job CPU seconds. These values check collector perturbation; they establish no speedup. The [local proof](../../artifacts/benchmark-followup-20261014/e2e-direct-body-profile/profile-evidence.json) retains independent population checks, source preservation, complete inputs, and trace/result/receipt hashes. The earlier VSTest trace remains excluded because its stream lacks a complete terminator.

Complete stack prefixes to the existing test body account for 3,564,227,720 sampled allocation bytes. Their disjoint caller contexts are:

| Caller context | Sampled allocation weight, bytes |
| --- | ---: |
| Trulic semantic analysis | 1,755,532,520 |
| Trulic C# emission | 1,006,777,360 |
| Roslyn emission | 497,838,032 |
| Roslyn compilation creation | 160,140,920 |
| Roslyn syntax parsing | 115,421,728 |
| Trulic parsing | 23,973,048 |
| Other rooted test work | 4,434,096 |
| Generated assembly loading | 110,016 |

Another 2,416,670,416 sampled bytes lack a complete body prefix and remain unclassified. Weights estimate allocation traffic, not retained heap or exact stage costs. Within semantic analysis and C# emission, overlapping `ModuleAnalysis` stacks carry 1,493,221,536 and 655,826,472 bytes; their `BoundSites` subgroups carry 663,608,528 and 278,151,872 bytes. These nested weights must not be added. They justify inspecting repeated analysis construction and bound-site snapshots, while preserving immutable owner and scope semantics.

The 199,889 thread-stack events contain 13,153 `Managed` and 186,736 `External` samples. Only 3,658 managed samples have a complete body prefix; 9,435 lack the root and 60 contain an unresolved prefix. The corresponding external counts are 16,377/170,223/136. The runtime derives these labels from cooperative/preemptive GC mode; external samples can include native work and waits. They are not OS CPU measurements. Assembly-loading and wait-stack counts therefore cannot rank active CPU cost. [Runtime sample classification](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/vm/eventing/eventpipe/ep-rt-coreclr.cpp#L101-L118).

Inlining and worker tasks can remove the synchronous body root. Missing roots do not identify setup or framework overhead. The compact summary cannot rank rootless managed stacks; the complete decoded stacks remain available. This direct-host profile does not measure VSTest discovery or invocation overhead.

The whole captured host reports 335/134/16 GC starts at depths 0/1/2. Generic runtime suspension pairing has 22 nested starts and 22 unmatched ends. Its 3,170.887 ms sum is not a reliable GC pause total or GC CPU cost: the decoder does not separate suspension reasons, and the profiler itself suspends the runtime for sampling. Setup, private validation, post-run waiting, and rundown also remain in scope. [Runtime sampling suspension](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/vm/eventing/eventpipe/ep-rt-coreclr.cpp#L135-L145).

These are one-off diagnostic samples, not CI timing assertions or a retained optimization.

## Further opportunities

1. Extend early filtering checks beyond the measured target and bounded parser span. The parser check preserves two existing directives; broader region coverage remains unmeasured.
2. Investigate compiler unit-test coverage concentration. The saved September 18 Stryker report, at source `5701355a27d3618099af0bfed8e0db34489bbaa2`, links 39.5% of coverage edges to the 694-row extern-taint claimant grid. Its rows call full semantic analysis and then taint analysis. Preserve its axes and refusal checks when separating focused owner tests from pipeline checks; removing rows would change coverage.
3. Measure reference-compilation reuse together with the shared mutation schemas and outcome cache now on main; see [ADR-0037](../adr/0037-mutation-variants-share-one-load-and-a-cache.md). The original suggestion to compile variant dispatch once predates that implementation.
4. Investigate extracted citation facts while preserving corpus enumeration and the existing untracked-document and citation-limit counterexamples. The separate reader member-map cache was rejected: opposite-order pairs across the same 300 tests reduced reported test duration only 0.7%, while sampled tree RSS rose about 7%. The [local member-cache summary](../../artifacts/perf-goal-20261013/reader-members/artifacts/test-helper-results/reader-members-abba-summary.json) preserves those measurements. Neither cache is retained.
5. Measure memory before raising mutation worker counts. The historical four-to-eight-worker comparison improved wall time by about 1.47x while both runs approached system memory exhaustion. It is a different source revision and is not a before/after result for this branch.

Follow-up assessments examine [compiler and generated runtime costs](2026-10-13-compiler-performance-assessment.md), [native mutation execution](2026-10-13-native-mutation-performance-assessment.md), the [BenchmarkDotNet workload audit](2026-10-13-benchmarkdotnet-assessment.md), and [25 current benchmark measurements](2026-10-13-benchmarkdotnet-results.md).

## Validation

The final Release build succeeds with no warnings or errors. The affected source-index, reader, workflow, and citation checks pass all 308 tests with exit zero. A separate deferred-discovery check executes all seven source-index cases, including both theory rows. Initial restricted-process citation checks hit file-access failures; the normal-shell rerun passes the complete selected population.

Wall-clock samples are investigation evidence. CI enforces the source-index behavior through its E2E tests; it does not enforce the timings in this report.
