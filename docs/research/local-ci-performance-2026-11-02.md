# Local CI performance measurements

Measured on 2026-11-02 against unchanged main `5a3c3a373d6de819a74b0aba5549a9073b94010b`, in `C:/Dev/trulic-perf-local-20261102`. No GitHub run was started. Product code, tests, and workflows were not changed.

## Environment and method

Windows, Intel Core i9-13900H (14 cores, 20 logical processors), approximately 32 GiB installed RAM; .NET SDK 10.0.400, installed target runtime 10.0.14; dotnet-coverage 18.7.0; BenchmarkDotNet 0.14.0. Local zone: W. Europe Standard Time. Git uses `core.autocrlf=true`. Release configuration and `TRULIC_GRIDS=sampled` match the PR grid selection, not main's full-grid mode. Server GC remains as configured by the repository.

The machine was not idle or reserved. Workloads launched by this investigation ran sequentially. Background load, filesystem caches, thermal state, and profiler overhead remain limitations. These observations are local Windows results, not predictions for Ubuntu hosted runners.

An artifact-only Python wrapper using psutil 7.2.2 records the command, process exit status, wall time, sampled descendant CPU/I/O, summed working set, TRX counters, per-class durations, and a hash of sorted class/test-name/outcome tuples as TRX reports them. It samples approximately every 0.5 seconds. Short-lived processes can escape sampling; CPU and process counts are lower bounds. Summed working sets can count shared pages more than once. I/O byte counters include cached/logical I/O and do not establish physical-disk wait time.

Raw evidence and the wrapper are under `C:/Dev/trulic-perf-local-20261102/artifacts/local-perf/`, archived at `C:/Dev/trulic/artifacts/local-ci-performance-2026-11-02.zip`. The archive excludes the installed psutil package; install version 7.2.2 into the wrapper's `python-tools` directory to reproduce its resource sampling. This is a one-off investigation, not a new CI assertion or a committed measurement harness.

## Full sampled E2E run

Command: `dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --results-directory <results> --logger "trx;LogFileName=tests.trx"`.

- Wall time: 305.90 seconds; sampled descendant CPU: 3,194.44 seconds, approximately 10.4 CPU-seconds per wall second.
- Sampled peak summed working set: 2.36 GiB. Mean whole-machine CPU utilization: 70.0%; other workloads were present.
- Exactly 45,012 tests executed: 45,009 passed, three failed, none skipped. Process exit: 1. This is not a clean validation baseline.
- The run sampled at least 183 Python child processes, plus shell and Git children. Fast children can be missed.

Selected class durations are sums of individual test durations, not additive wall-time shares:

| Class | Executed rows | Sum of test seconds |
|---|---:|---:|
| WorkflowMutationHonestyTests | 700 | 250.08 |
| PatternPositionGridTests | 1,515 | 222.84 |
| RoundedResultSlotGridTests | 6,511 | 155.11 |
| CitationIntegrityTests | 16 | 152.88 |
| QualifiedPatternHeadIdentityE2ETests | 405 | 146.49 |
| EmittedCodeInferenceGateTests | 599 | 138.54 |

The final finishing class was `EmittedCodeInferenceGateTests`: it started at 15:42:29 local time and finished at 15:44:48. `PatternPositionGridTests` finished at 15:44:27. Scheduling and contention matter: the pattern grid takes about a minute in isolation below, versus over three minutes inside this concurrent run. Sharding solely by row count would miss this difference.

The workflow class includes 660 cases of `ARun_PublishesOnlyWhenItLostNothing`. Each calls the real aggregate Python script through `RunAggregate`, with a fresh directory and child process. Its validation contract should remain intact; source evidence does not justify replacing script execution with a reimplementation.

A subsequent isolated run of this class finishes in 51.95 seconds, exit zero, with all 700 tests passed. Its reported identities/outcomes match the corresponding full-run population. Its summed test duration is 47.50 seconds, versus 250.08 in the concurrent run. These single observations make contention and scheduling a priority for a controlled experiment. They do not establish a fivefold speedup available from sharding.

## Coverage comparison

Filter: `FullyQualifiedName~Trulic.Compiler.Tests.E2E.PatternPositionGridTests`. Each fresh test process uses the same built assembly and filter. Runs occur in off/on/on/off order. Collected runs wrap the same test command with `dotnet-coverage collect -f cobertura -o <report>`.

| Run order | Coverage | Wall seconds | Sampled CPU seconds | Sampled peak working set, GiB |
|---|---|---:|---:|---:|
| 1 | Off | 65.23 | 188.64 | 1.11 |
| 2 | On | 69.83 | 197.16 | 1.62 |
| 3 | On | 70.90 | 191.97 | 1.65 |
| 4 | Off | 67.97 | 187.25 | 1.10 |

Means: 66.60 seconds without collection and 70.37 with collection, a 5.65% increase in this small comparison. Two observations per mode do not establish significance or whole-suite overhead. The collector also adds processes and report serialization; this measures its end-to-end cost, not only instrumentation probes.

All four processes exit zero and execute exactly 1,515 passed tests, without failures or skips. All four sorted identity/outcome hashes equal `2f3963a37b63fc784ff88c2416bf476de2e3c62b739254f7bef393868b186609`.

The two collected reports agree on every root coverage total and sorted filename/line/branch/condition-coverage record checked. Both report 29,741/132,896 covered/valid lines and 17,768/75,425 branches. These subset reports do not replace CI's merged coverage gate and are not comparable to its thresholds.

## Build and discovery

- A fresh E2E project build, including restore and dependency acquisition, finishes in 51.31 seconds with no warnings/errors. This was setup, not a controlled cold-cache comparison; a small tooling installation overlapped it.
- MSBuild records 39.53 aggregate task seconds in seven Csc calls, 6.82 seconds in a download task, 0.22 seconds in copy tasks, and 0.73 seconds in assembly-reference resolution. Nested/parallel task times cannot be added as wall-time shares. Csc includes compiler/analyzer/generator work, not Roslyn binding alone.
- A later unchanged build with `--no-restore` finishes in 3.07 seconds, exit zero, with no Csc invocation in its performance summary. Re-running a build command is not equivalent to recompiling every project.
- `dotnet test --no-build -c Release --list-tests` finishes in 8.74 seconds, exit zero. Its output has 45,006 named entries; actual execution has 45,012 rows. Listing is not evidence of exact executed population. This measures command startup plus discovery/listing, not xUnit execution overhead.

## Roslyn phase measurements

The existing `VerificationRuntimeBenchmarks` phase methods run on the fifty-row fixture: one process launch, one warmup, three measured iterations per method. All three benchmarks execute successfully; the command exits zero. BenchmarkDotNet confirms .NET 10.0.14 and concurrent server GC. The setup checks source identity, rejects invalid fixtures, and checks the discovered verification rows.

| Independent phase | Mean milliseconds | Standard deviation, milliseconds | Managed allocation per operation |
|---|---:|---:|---:|
| Parse emitted C# | 3.495 | 1.0885 | 674.26 KiB |
| Fresh binding and PE emission, pre-parsed trees | 130.074 | 12.5633 | 3,754.64 KiB |
| Load frozen PE and discover manifest | 2.082 | 0.1755 | 34.39 KiB |

This short run has very wide confidence intervals. It establishes a strong candidate cost center in this fixture, not a precise stable latency, a whole-suite CPU profile, or a speedup over October measurements. The independent phases must not be summed as a measured pipeline duration. The binding benchmark already uses the production reference template, so it does not establish the benefit of adding that optimization again.

Reproduction: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*Phase_ParseCSharp*' '*Phase_BindAndEmit*' '*Phase_LoadAndDiscover*' --warmupCount 1 --iterationCount 3 --launchCount 1 --artifacts artifacts/local-perf/benchmarks`.

## Existing failures and scope limits

The unchanged Windows run fails these tests:

1. `EndToEndTests.Governance_MermaidOutput_NotEmpty`: expected LF after `flowchart LR`; actual output has CRLF.
2. `LifecycleAcceptanceTests.ThePage_ShowsTheDiagram_TheStartNode_TheFinalStates_AndTheMatrix`: the expected Mermaid substring uses LF, while the embedded diagram uses CRLF.
3. `TransitionHandlesExecutionTests.AFieldMachineWithAStateSeed_HasNoReplay`: an LF-specific source search returns -1 on the CRLF checkout, then substring extraction throws.

These findings remain a recorded cause list outside the performance change scope. The TRX contains their stacks and reproduction evidence at the source SHA above. No gate was suppressed and no failing row was removed. The isolated coverage comparison uses passing rows and checks the full selected population independently of these failures.

## Decisions supported so far

1. Target expensive E2E classes and their scheduling before reducing coverage. Preserve test identities, derived populations, and coverage aggregation when trialling partitions.
2. Investigate repeated work in the workflow-script and citation tests as well as generated-code compilation. The E2E suite is not exclusively a compiler benchmark.
3. Retain coverage collection. This representative grid does not show a large enough collector cost to explain the entire E2E bottleneck.
4. Distinguish fresh builds across runners from incremental build invocations. Build reuse can reduce runner cost, but artifact transfer and dependent-job delays still require hosted validation.
5. Do not buy faster storage on this evidence. CPU work is substantial; physical-disk stalls have not been measured. Do not infer xUnit execution overhead from discovery time alone.

Remaining questions include repeated compilation input fingerprints, GC versus Roslyn CPU attribution, physical I/O wait, full-suite collector overhead, and native-mutation schema fallback frequency. These measurements narrow the next experiments; they do not claim to answer those questions.
