# Native mutation and verification performance assessment

The current small fixture spends most execution-stage time in repeated C# compilation. Its verify rows execute in milliseconds. Compiler-work reuse is the first native mutation opportunity; this does not establish general application speed or a measured optimization gain.

## Current measurement

Source `c7377fc932ba6b2f47bd59eb24844e69483abd28`, branch `spike/test-mutation-performance`; SDK 10.0.400; runtime .NET 10.0.12; 20 logical processors. A focused Release build of [Trulic.Benchmarks](../../src/Trulic.Benchmarks/Trulic.Benchmarks.csproj) succeeds, exit 0, zero warnings/errors, 33.40 seconds.

An artifact-only reflection helper reuses the analyzed two-module [MutationVariantBenchmarks](../../src/Trulic.Benchmarks/MutationVariantBenchmarks.cs) fixture. The variant changes `Grade` from `n < 10` to `n <= 10`. Setup validates the green baseline and deliberately failing variant. One additional warmup precedes five measured iterations. Parse, semantic analysis, reference discovery, and setup are outside these phase timings. Compile/load includes C# parsing, Roslyn emit, and collectible loading; execution includes instrumentation and failure enrichment. See [VerificationPipeline](../../src/Trulic.Verification/Internal/VerificationPipeline.cs) and [VerificationExecutor](../../src/Trulic.Verification.Execution/VerificationExecutor.cs).

| Iteration | Emit ms | Compile + load ms | Discover ms | Execute eight rows ms |
|---|---:|---:|---:|---:|
| 1 | 15.9611 | 155.3167 | 0.9494 | 1.8303 |
| 2 | 20.1795 | 89.5666 | 0.8298 | 1.6443 |
| 3 | 23.7172 | 109.4470 | 0.8388 | 1.6740 |
| 4 | 29.7358 | 180.9026 | 0.9019 | 1.7089 |
| 5 | 16.0218 | 88.3984 | 0.8647 | 1.6824 |
| Median | 20.1795 | 109.4470 | 0.8647 | 1.6824 |
| Mean | 21.1231 | 124.7263 | 0.8769 | 1.7080 |

Compile/load takes 84.0% of the sum of mean phase times (148.4342 ms). These are elapsed times, not CPU usage. Each iteration asserts exactly eight target/state results: seven Verified, one Failed. The `Grade_graded_Case3` failure is intentional, not a regression. Recorded entries are `Take_take_Case1/2`, `Subtotal_adds_Case1/2`, `Grade_graded_Case1/2/3`, and `Lamp_turns_on`; the transition row targets `Bench.MutationApp.Lamp`.

The same process generates six variants in one 1.0957 ms sample. Separately, [MutationSweepBenchmarks.Sweep_Serial](../../src/Trulic.Benchmarks/MutationSweepBenchmarks.cs) completes six variants in 1,270.5438 ms, with baseline/setup excluded. This full sweep includes per-variant analysis, oracle selection, compilation when needed, and default equivalence assessment. A supplementary serial run records exactly three DistinguishedByRowFailure, one DistinguishedByAnalysis, and two Indistinguishable; other outcomes have zero members. Executed-row counts total nine: Take 2, rejected Take 0, Lamp 1 + 1, Subtotal 2, Grade 3. The analysis-rejected variant never reaches execution.

The successful helper command exits 0 in 7.742 seconds including its build; internal setup/measurement/sweep wall time is 5.666 seconds. The count-only command exits 0 in 5.736 seconds. An initial helper run exits 1 because its transition subject expectation incorrectly names `Lamp.TurnOn`; correcting it to the manifest's shape subject produces the successful run. Production code is unchanged.

Local raw evidence: [measurement.json](../../artifacts/performance-spike-20261013/native-phases/measurement.json), SHA-256 `d4a0d20482502d0de82790403c338570e66bf16e7a3d7141369237cc2a5ae387`; [outcomes.json](../../artifacts/performance-spike-20261013/native-phases/outcomes.json), SHA-256 `474e86a2ecf0977b17562456c5e2d736a5d9bbe9d04f8d70857b3973060b4725`. Benchmark assembly SHA-256: `0E093380644BB49C466EBA77AF428C51479E3C502F78A2604A9465FCD95CFD3F`. Measurements occur at 08:33 and 08:35 UTC on 2026-10-13. These ignored artifacts are one-off evidence; the table preserves measurements if those files disappear.

Command: `dotnet run --project artifacts/performance-spike-20261013/native-phases/NativePhases.csproj -c Release -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -- C:\Dev\trulic C:\Dev\trulic\artifacts\performance-spike-20261013\native-phases\measurement.json`. The count-only invocation replaces the output filename with `outcomes.json` and appends `--outcomes`. The helper loads the focused benchmark build and keeps its own sources/output under ignored artifacts.

## Where work repeats

[MutationRunner](../../src/Trulic.Verification/Mutation/MutationRunner.cs) substitutes one module, then analyzes the entire module set for each variant. Analysis and baseline coverage gates can avoid compilation. For covering variants, [ExecutionStage.Load](../../src/Trulic.Verification/Internal/ExecutionStage.cs) emits every module, reads extern implementation sources, and calls `CompileInMemory`. That method reparses every generated source and creates a fresh Roslyn compilation and collectible assembly. Entry filtering happens after loading: fewer selected rows do not reduce compile inputs.

Metadata references already use a process-wide lazy cache in [VerificationPipeline](../../src/Trulic.Verification/Internal/VerificationPipeline.cs). [IncrementalDriver](../../src/Trulic.Verification/IncrementalDriver.cs) retains a loaded stage for repeated requests and reloads when stale. Native mutation uses a fresh stage per variant. Its equivalence/proof work serializes on `_smtGate`; equivalence is on by default, proof tier optional. Unique variants intentionally bypass the proof cache. See [MutationRunOptions](../../src/Trulic.Verification/Mutation/IMutationRunner.cs).

## Candidate gains

1. Reuse unchanged generated source and syntax trees, then derive Roslyn compilations from a baseline snapshot. Preserve complete compilation inputs and fresh collectible assembly ownership. This targets the dominant measured phase; unique compiled variants offer little ordinary cache reuse. Dependency-sensitive emission and analysis must remain owned by the shared compiler pipeline.
2. Consider mutation schemata after measuring reuse: emit switchable variants and amortize compilation. [ADR-0019](../adr/0019-mutation-analysis-native-model.md) retains naive recompilation initially and names schemata as a later alternative. Preserve per-variant analysis rejection, independent oracles, branch identity, outcome mapping, and lifecycle isolation. This changes the design.
3. Bound compiler concurrency by measured throughput and memory. The default allows one variant per logical processor while Roslyn can also perform concurrent work. The runner additionally schedules a task and blocks each parallel iteration for its timeout. This is a scheduling candidate, not a demonstrated stall; the existing serial/default sweep benchmark can measure it.
4. For large populations, index oracle rows by reachable target and share declaration closures. [MutationOracleIndex](../../src/Trulic.Verification/Mutation/MutationOracleIndex.cs) traverses the graph separately for every declaration, potentially retaining quadratic reachability sets. The runner scans all oracle rows per variant. [MutationVariantGenerator](../../src/Trulic.Compiler/Analysis/Mutation/MutationVariantGenerator.cs) and [MutationRewriter](../../src/Trulic.Compiler/Analysis/Mutation/MutationRewriter.cs) walk module positions per edit, although unchanged AST subtrees remain shared. The small generation sample does not justify prioritizing this over compilation.

As an illustrative bound, halving only compile/load improves this measured stage about 1.72x. Removing that phase entirely caps the improvement near 6.26x, before analysis and solver costs outside this phase sample. Neither is an achieved gain.

## Limits and historical evidence

The historical 607 ms / approximately 90% Roslyn claim appears in [MutationVariantBenchmarks](../../src/Trulic.Benchmarks/MutationVariantBenchmarks.cs) and its introducing [August 6 commit](https://github.com/trulic/trulic/commit/017c826dad89bdebade36426083d77e7a7855bb5). It describes an earlier `examples/` gate, not this fixture or current run. No original raw phase record was identified here; it cannot serve as a before/after baseline.

Five iterations remain noisy and include JIT/GC effects. They do not establish stable throughput. Process-wide managed allocation deltas range from 6.35–6.46 MB for emission and 6.19–33.82 MB for compile/load; background allocation can enter these counters. Peak working set is 247,697,408 bytes across the whole helper, including setup and sweeps, not a per-variant requirement. Unload initiates reclamation and does not synchronously recover all memory.

Ordinary generated business-rule runtime avoids repeated verifier compilation, but these instrumented rows do not compare it against handwritten C#. Saved March parser/emitter artifacts concern older sources. The [Stryker assessment](2026-10-13-test-mutation-performance.md) measures mutation of Trulic's C# implementation; its 3.83x focused-file gain does not measure native mutation, verification, or generated application runtime.

The durable benchmark classes have a [smoke gate](../../src/Trulic.Benchmarks/BenchmarkSmoke.cs), which checks execution failures, not timing budgets. This investigation introduces no performance regression test and makes no CI-enforced speed claim.
