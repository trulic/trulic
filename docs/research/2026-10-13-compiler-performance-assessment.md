# Compiler and generated runtime performance assessment

Date: 2026-10-13. Inspected source: `c7377fc932ba6b2f47bd59eb24844e69483abd28`, branch `spike/test-mutation-performance`. This is a source audit and review of existing measurements; no new build or benchmark ran for this assessment.

Trulic has a promising execution model and identifiable optimization opportunities. Current evidence does not establish that representative Trulic applications are fast, or faster than competing approaches.

## What executes in an application

Functions become ordinary C# static methods, shapes become sealed records, and union payloads become record objects. `Option<T>` and `Result<T,E>` are value types. This avoids an interpreter loop for the generated rule body, but does not remove record allocation, collection work, checks, or host calls. See [FunctionEmitter](../../src/Trulic.Compiler/CodeGen/FunctionEmitter.cs#L50), [ShapeEmitter](../../src/Trulic.Compiler/CodeGen/ShapeEmitter.cs#L51), [UnionEmitter](../../src/Trulic.Compiler/CodeGen/UnionEmitter.cs#L37), [Option](../../src/Trulic.Runtime/Option.cs#L6), and [Result](../../src/Trulic.Runtime/Result.cs#L5).

Functions with `verify` blocks retain parameter, local, and branch instrumentation in generated code. With no active context, the runtime reads an `AsyncLocal` and returns; value formatting occurs only during capture. This is a production overhead to measure for tiny, frequently called rules. See [instrumentation selection](../../src/Trulic.Compiler/CodeGen/FunctionEmitter.cs#L220), [binding emission](../../src/Trulic.Compiler/CodeGen/ExpressionEmitter.cs#L1554), and [runtime guards](../../src/Trulic.Runtime/Verification/VerificationContext.cs#L98).

Concrete collection candidates:

- `TrulicList.Distinct` compares each new value with every retained value. Unique input requires exactly `n(n−1)/2` equality calls. A hash set with the declared equality and consistent hash could preserve first-occurrence order. This is an algorithmic opportunity, without a measured wall-clock gain. See [Distinct](../../src/Trulic.Runtime/TrulicList.cs#L111) and [equality/hash owner](../../src/Trulic.Runtime/TrulicEquality.cs#L21).
- `Flatten` repeatedly adds to an immutable list, creates an array, then constructs another immutable list. A builder could remove intermediate materialization. See [Flatten](../../src/Trulic.Runtime/TrulicList.cs#L234).
- List equality compares via two indexed lookups per element; lockstep enumeration is a candidate. List-producing operations materialize immutable storage, and reference-element conversion scans for nulls. See [Equals](../../src/Trulic.Runtime/TrulicList.cs#L131), [conversion](../../src/Trulic.Runtime/TrulicList.cs#L174), and [From](../../src/Trulic.Runtime/TrulicList.cs#L227).
- Maps use an immutable sorted dictionary and the language ordering comparer to preserve deterministic key order. Any representation change must retain that behavior. See [map storage](../../src/Trulic.Runtime/TrulicMap.cs#L13).

## Compiler and editor opportunities

The source generator parses through a per-file incremental provider, then collects all results. A changed file triggers one callback that analyzes and emits the whole module set. Dependency-aware analysis and emission offer the strongest structural opportunity for large projects and frequent edits. Global checks, hint collisions, and project-wide branch identifiers constrain invalidation. See [generator collection and callback](../../src/Trulic.SourceGenerator/TrulicGenerator.cs#L102), [analysis](../../src/Trulic.SourceGenerator/TrulicGenerator.cs#L178), and [canonical emission](../../src/Trulic.Compiler/CodeGen/CodeGenPipeline.cs#L142).

The semantic pipeline shares one full `ModuleAnalysis` per rewritten module across later passes. Emission separately builds analysis for the source and emission trees. Each build reconstructs a project name map and inventories declared types across all modules. Shared immutable project indexes could reduce repeated work. Source and emission binding differ, so indiscriminate reuse would change semantics. See [analysis set](../../src/Trulic.Compiler/Analysis/ModuleAnalysisSet.cs#L20), [project scans](../../src/Trulic.Compiler/Analysis/ModuleAnalysis.cs#L549), and [two emission analyses](../../src/Trulic.Compiler/CodeGen/CSharpEmitter.cs#L77).

Several improvements already exist: project-level module lookup and callee-intent inference, one hash computation per project emission, no hash computation without verify rows, and strongly connected component/bitset sharing for transitive hashes. Their existence establishes reduced duplicated work, not an aggregate speedup. See [semantic preprocessing](../../src/Trulic.Compiler/Analysis/SemanticAnalyzer.cs#L235), [emission preprocessing](../../src/Trulic.Compiler/CodeGen/CodeGenPipeline.cs#L155), and [transitive hash implementation](../../src/Trulic.Compiler/Analysis/LogicHasher.cs#L489).

The lexer materializes token text; the parser uses recursive descent. Allocation reduction is possible, but the repository explicitly requires profiling before parser optimization. See [lexer](../../src/Trulic.Compiler/Syntax/Lexer.cs#L409), [parser facade](../../src/Trulic.Compiler/Syntax/TrulicParser.cs#L59), and [parser guide](../agents/compiler.md#parser).

## Quantitative evidence and limits

| Existing evidence | Recorded result | Limit |
| --- | --- | --- |
| Local March 25 parser report | Shared: 193.944 µs and 345.66 KB; mixed large: 3.938 ms and 4,258.42 KB | Historical parser, unknown source SHA. |
| Local March 25 emission report | Shared memory: 8.817 µs; shared file: 735.669 µs | Historical emitter and filesystem; unknown source SHA. |
| ADR-0032 text comparison | Long common prefix: 1.9× / 2.0× / 7.9× host ordinal comparison at 8 / 64 / 512 characters | Microbenchmark; includes generic dispatch; Unicode ordering differs on supplementary characters. |

The local reports use BenchmarkDotNet 0.14.0, one launch, three warmups and three iterations, .NET 10.0.5, and an i9-13900H. Their log filenames date the runs to 2026-03-25. They are ignored local artifacts with no source SHA: [parser report](../../BenchmarkDotNet.Artifacts/results/Trulic.Benchmarks.ParserBenchmarks-report-github.md), [parser log](../../BenchmarkDotNet.Artifacts/Trulic.Benchmarks.ParserBenchmarks-20260325-195606.log), and [emission report](../../BenchmarkDotNet.Artifacts/results/Trulic.Benchmarks.EmitToFileBenchmarks-report-github.md). The recursive-descent parser arrived later, in commit `047b52e45c47ef3077ff8e9437f9a6728a387b4e` on 2026-06-02. These numbers cannot describe the inspected head.

The text measurements live in [ADR-0032](../adr/0032-string-orders-by-code-point.md#consequences), with the measured shape defined by [TextOrderingBenchmarks](../../src/Trulic.Benchmarks/TextOrderingBenchmarks.cs#L39). The ADR's latest change is `667d5775a933e67db657f1933a7cbc8a4f322573` (2026-09-15); it does not identify the measurement's exact source SHA or machine. This is a narrow comparison with the host operation, not a competitor benchmark.

## Measurement priority

1. Extend the [current recorded-SHA baselines](2026-10-13-benchmarkdotnet-results.md) with unchanged warm and one-file edit cases over realistic import graphs. Profile analysis allocation and dependency invalidation.
2. Add actual generated rule execution benchmarks: scalar decision, checked alias, union match, list distinct/flatten, and map operations. Compare equivalent handwritten C# under the same semantics; include allocation and inactive/active trace contexts.
3. Measure shared project-index prototypes and collection changes independently, preserving diagnostics, emitted output, ordering, equality, and null policy.

Existing harnesses need careful interpretation. [FullPipelineBenchmarks](../../src/Trulic.Benchmarks/FullPipelineBenchmarks.cs#L46) omits Roslyn compilation and verification, and calls each emitter without the whole-project orchestration. The inspected [SourceGeneratorBenchmarks](../../src/Trulic.Benchmarks/SourceGeneratorBenchmarks.cs) warm edit adds a function. The [subsequent benchmark refresh](2026-10-13-benchmarkdotnet-assessment.md) separates that workload from a body-only edit and validates both outputs. [ParseBenchmarks](../../src/Trulic.Benchmarks/ParseBenchmarks.cs#L9) uses a handwritten boundary-parser analogue, not generated code. [VerificationRuntimeBenchmarks](../../src/Trulic.Benchmarks/VerificationRuntimeBenchmarks.cs#L144) separates emission, Roslyn compilation, and loaded entry execution; it does not isolate ordinary production rule calls.

CI runs the benchmark smoke harness once per method to catch failures. It does not assert latency thresholds or performance regressions; [ADR-0004 records this limit](../adr/0004-live-verification-lsp-integration.md#live-verification-lsp-integration-on-top-of-the-unified-runtime), and [Program.cs](../../src/Trulic.Benchmarks/Program.cs#L4) defines the smoke behavior. This report records investigation findings, not new CI performance assertions.
