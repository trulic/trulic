---
status: accepted
date: 2026-12-11
---

# One Core-IR evaluator for pure Trulic

## Context

A mutation variant ran as compiled C#. The runner analyzed the variant, emitted C#, compiled it with Roslyn, loaded it, and ran the variant's oracle rows ([ADR-0019](0019-mutation-testing-execution.md), [ADR-0037](0037-mutation-variants-share-one-load-and-a-cache.md)). ADR-0037 cut the load count with mutant schemata over emitted C#, and a single-function fast path in `SemanticAnalyzer` cut the analysis. Both were copies of work the compiler already does: the schema walked emitted text to decide which method bodies a variant changed, and the fast path re-typed a function against a stripped copy of its module. Each copy needed its own parity tests, and each had cases it could not carry.

ADR-0037 rejected an interpreter for the rows because row execution cost 0.05 s. That measured the wrong thing. The cost the interpreter removes is the emit, the compile and the load, not the execution. [ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md) gives a lowered Core IR that decides every construct once, so a reader of it does not decide again how a `match`, a `table` or a `transitions` block runs.

## Decision

**One evaluator.** `CoreEvaluator` (`Trulic.Compiler/CoreIr/Evaluation/`, internal) runs pure Trulic over the lowered Core IR. It is the only interpreter of Trulic in the repository.

- It uses the value semantics of `Trulic.Runtime`: the runtime scalars, `Rational`, the rounding and checked arithmetic, `TrulicList`, `TrulicMap`, and `TrulicOrdering`. A declared record, case or function value is an evaluated value (`EvaluatedValues.cs`) that names its host type the way the emitted C# does (`HostTypeNames`). `Trulic.Runtime` gives `InternalsVisibleTo` to `Trulic.Compiler` and `Trulic.Verification.Execution` for this; the public surface does not change.
- It is deterministic and single-threaded. One evaluator runs on one thread at a time.
- Each run has a step budget and a call-depth budget, and it checks the stack. A run past a budget, and every construct the evaluator does not run (`CoreUnresolved`, host code, an extern), throws `CoreEvaluationRefusal`. A refusal says nothing about the row; the caller runs compiled C# instead. The evaluator starts no task and loads no assembly, and the run's cancellation token stops it.
- A fault of the evaluator itself (`InvalidCastException`, `NullReferenceException`, `KeyNotFoundException`) is a refusal too, never a failed row. Typed C# of a checked program does not throw these.

**The same evidence as the emitted C#.** `CoreEvaluator.Rows` gives one `VerifyEntry` per verify row and value judgement, named, placed and ordered as the emitted manifest does. The verification executor runs them on a `CapturingRunContext`. Each row records what the emitted row records, in the same order: the subject, the calls, each branch site and outcome, the bindings of a trace, a thrown validation, and the message and values of a failure. The branch sites have their own tables (`CoreBranchSites`), so evidence compares by site (target, kind, place) and outcome, not by id.

**Mutation on the evaluator, with a continuous oracle.** For a pure scope (a `MutationScope` with no extern host code):

1. The runner runs the scope's selected baseline rows on the evaluator and compares each result with the baseline's emitted result, field by field (`CoreEvaluatorParity.Differences`).
2. If every row agrees, each variant of the scope runs on an evaluator built over the variant's analyzed modules.
3. If any row differs or is refused, the scope runs as compiled C# (`ExecutionStage.IncrementalVariantRunner`). A variant the evaluator refuses, or that passes the wall clock on it, runs as compiled C# too.

A scope with host code runs as compiled C# in a collectible load context, through `IncrementalVariantRunner`. The outcome cache, the wall clock and the classification do not change.

**What the run reports.** `MutationRunReport.Evaluator` counts the variants that ran on the evaluator, and lists each fallback and each baseline difference. `trulic compile -v` prints them after the phase times. A difference is not an error: the scope still gets compiled-C# verdicts.

**Removed.** Mutant schemata (`MutationSchema`, `MutationSchemaStage`, the `IVariantBatchStage` seam) and the single-function analysis fast path (`SemanticAnalyzer.ScopeMutationContext`, `TryAnalyzeSingleFunctionMutation`). Every variant is analyzed with `SemanticAnalyzer.AnalyzeForMutation`.

This supersedes the "one load for many variants" and "seam" parts of ADR-0037, and its rejection of an interpreter. The outcome cache of ADR-0037 stays.

## Alternatives rejected

- **Interpret the syntax tree or the Typed IR.** Each would decide again how a domain construct runs, beside the emitter. Core IR decides it once for both. PR #1630 walked the syntax tree and had to copy the emitter's decisions to agree with it.
- **Trust the evaluator without the continuous oracle.** The differential tests cover the corpus in this repository, not an adopter's project. The oracle checks the evaluator on each scope it runs, against the C# that the build itself ran, at the cost of one run of the selected rows.
- **Keep the schemata for scopes the evaluator refuses.** A second fast path keeps a second set of parity rules. A refused scope pays the incremental compile instead.

## Consequences

- Two semantics of Trulic exist: the emitted C# and the evaluator. The differential tests (`CoreEvaluatorDifferentialTests`, `DocSnippetsEvaluatorParityTests`) compare their evidence over the repository project, an adopter fixture and the executed documentation snippets. Each comparison can go red; a deliberate evaluator bug shows it.
- The evaluator refuses what it does not run yet. A refused construct costs speed, never a verdict.
- Every variant now runs the full mutation analysis. The prepare phase is slower than with the fast path; the emit and compile it saves are larger.
- Sampling, replay, landing pre-falsification and equivalence still use their own execution. Moving them onto the evaluator is follow-up work (#1649).
