---
status: accepted
date: 2026-12-11
---

# One Core-IR evaluator for pure Trulic

## Context

A mutation variant ran as compiled C#. The runner analyzed the variant, emitted C#, compiled it with Roslyn, loaded it, and ran the variant's oracle rows ([ADR-0019](0019-mutation-analysis-native-model.md), [ADR-0037](0037-mutation-variants-share-one-load-and-a-cache.md)). ADR-0037 cut the load count with mutant schemata over emitted C#, and a single-function fast path in `SemanticAnalyzer` cut the analysis. Both were copies of work the compiler already does: the schema walked emitted text to decide which method bodies a variant changed, and the fast path re-typed a function against a stripped copy of its module. Each copy needed its own parity tests, and each had cases it could not carry.

ADR-0037 rejected an interpreter for the rows because row execution cost 0.05 s. That measured the wrong thing. The cost the interpreter removes is the emit, the compile and the load, not the execution. [ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md) gives a lowered Core IR that decides every construct once, so a reader of it does not decide again how a `match`, a `table` or a `transitions` block runs.

## Decision

**One evaluator.** `CoreEvaluator` (`Trulic.Compiler/CoreIr/Evaluation/`, internal) runs pure Trulic over the lowered Core IR. It is the canonical interpreter of Trulic. Across #1649 it replaces the others in the repository. The conjecture sampler runs on it, and the sampler's own interpreter is deleted. `LandingConstantJudge` still runs Trulic on its own until then.

- It uses the value semantics of `Trulic.Runtime`: the runtime scalars, `Rational`, the rounding and checked arithmetic, `TrulicList`, `TrulicMap`, and `TrulicOrdering`. A declared record, case or function value is an evaluated value (`EvaluatedValues.cs`) that names its host type the way the emitted C# does (`HostTypeNames`). `Trulic.Runtime` gives `InternalsVisibleTo` to `Trulic.Compiler` and `Trulic.Verification.Execution` for this; the public surface does not change.
- It is deterministic and single-threaded. One evaluator runs on one thread at a time.
- Each run has a step budget and a call-depth budget, and it checks the stack. A run past a budget, and every construct the evaluator does not run (`CoreUnresolved`, host code, an extern), throws `CoreEvaluationRefusal`. A refusal says nothing about the row; the caller runs compiled C# instead. The evaluator starts no task and loads no assembly, and the run's cancellation token stops it.
- A fault of the evaluator itself (`InvalidCastException`, `NullReferenceException`, `KeyNotFoundException`) is a refusal too, never a failed row. Typed C# of a checked program does not throw these.

**The same evidence as the emitted C#.** `CoreEvaluator.Rows` gives one `VerifyEntry` per verify row and value judgement, named, placed and ordered as the emitted manifest does. The verification executor runs them on a `CapturingRunContext`. Each row records what the emitted row records, in the same order: the subject, the calls, each branch site and outcome, the bindings of a trace, a thrown validation, and the message and values of a failure. The branch sites have their own tables (`CoreBranchSites`), so evidence compares by site (target, kind, place) and outcome, not by id.

- A `transitions` command runs in the order `TransitionEmitter` records evidence: the entry checks of the owner and the parameters, the call, then for each arm its guard, its arrow, its checks and its next state, then the `otherwise` sources, then `NotAllowed`. A fact replay runs as the emitted `Replay` does. The rejection type the emitted call records names the assembly of its compile, so the comparison drops assembly names from a rejection type.
- An example runs its fields and its record's checks when a row first reads it, and records them in that row only, as the emitted cached property (`X => __example_X ??= new(...)`) does. A failure leaves it to run again.
- A capability comes from the row that states it, from the run (`ctx.Now`, `ctx.CauseId`), or from the calling function, as the emitted call passes it. A collation a row states opens before the call and closes after it.

**Mutation on the evaluator, with a continuous oracle.** For a pure scope (a `MutationScope` with no extern host code):

1. Before any variant, the runner runs every baseline oracle row of the scope on the evaluator, built over the scope's analysis, and compares each result with the baseline's emitted result, field by field (`MutationEvaluatorStage.CheckScope`, `CoreEvaluatorParity.Differences`).
2. If any row's evidence differs, no variant of the scope runs on the evaluator. A row the evaluator refuses is out alone: a variant that selects it runs as compiled C#, and the scope's other variants do not.
3. Each other variant runs on an evaluator built over the variant's own analysis. The evaluator binds over the typing that analysis did, so the variant is typed once. If the evaluator refuses a selected row of the variant, or a budget runs out, the variant runs as compiled C# (`ExecutionStage.IncrementalVariantRunner`, or one load when its group has one variant).

**Incremental analysis.** A variant gets the diagnostics `SemanticAnalyzer.AnalyzeForMutation` reports, but a variant that changes the body of one function does not run the full analysis. `IncrementalAnalysis` holds the full analysis of the scope's baseline and runs `AnalyzeCore` again with the change. The per-module steps run over the changed module only, against a copy where every other declaration keeps only its signature. The whole-program steps keep the baseline's result. The diagnostics are the baseline's outside the changed function and the new run's inside it. The order of the analyzers stays in `AnalyzeCore`, and both paths run that one list. Any other change runs the full analysis, and the run counts it with its reason, for example a change that is not to a function body, a module that declares `transitions` or emits events, a changed signature or verify block, or a new call cycle. A module that declares a function whose parameters' alias checks raise a kind it declares also runs the full analysis: whether that function hands the kind on to its callers depends on its body. When a change gives its module an error below TRULIC3000, the module's complexity-ceiling warnings go, as in the full analysis. `IncrementalAnalysisParityTests` analyzes each variant the generator makes over the repository project and over a fixture of these cases both ways, and compares the diagnostics.

An evaluator run goes to the outcome cache of ADR-0037 under the same key as a compiled run, and a variant found there runs on neither. The wall clock of a compiled run (`VariantWallClock`) does not bound an evaluator run; its step and call-depth budgets and the cancellation token do.

A scope with host code runs as compiled C# in a collectible load context, through `IncrementalVariantRunner`. The outcome cache, the wall clock and the classification do not change.

**What the run reports.** `MutationRunReport.Evaluator` counts the variants that ran on the evaluator, and lists each variant that fell back, each baseline row the evaluator refused, and each baseline difference. It also counts the variants analyzed incrementally and lists the others with their reasons. `trulic compile -v` prints them after the phase times, at most ten lines of each list. A difference is not an error: the scope still gets compiled-C# verdicts. Tests read the same counts.

**Removed.** Mutant schemata (`MutationSchema`, `MutationSchemaStage`, the `IVariantBatchStage` seam) and the single-function analysis fast path (`SemanticAnalyzer.ScopeMutationContext`, `TryAnalyzeSingleFunctionMutation`). The incremental analysis above replaces the fast path.

This supersedes the "one load for many variants" and "seam" parts of ADR-0037, and its rejection of an interpreter. The outcome cache of ADR-0037 stays.

## Alternatives rejected

- **Interpret the syntax tree or the Typed IR.** Each would decide again how a domain construct runs, beside the emitter. Core IR decides it once for both. PR #1630 walked the syntax tree and had to copy the emitter's decisions to agree with it.
- **Trust the evaluator without the continuous oracle.** The differential tests cover the corpus in this repository, not an adopter's project. The oracle checks the evaluator on each scope it runs, against the C# that the build itself ran, at the cost of one run of the selected rows.
- **Keep the schemata for scopes the evaluator refuses.** A second fast path keeps a second set of parity rules. A refused scope pays the incremental compile instead.

## Consequences

- Two semantics of Trulic exist: the emitted C# and the evaluator. The differential tests compare their evidence over the repository project, an adopter fixture and the executed documentation snippets (`CoreEvaluatorDifferentialTests`, `DocSnippetsEvaluatorParityTests`), and over a fixture whose rows fail, throw and overflow (`CoreEvaluatorFixtureTests`). A test changes one field of a result at a time and shows the comparison reports each field it reads.
- The evaluator refuses what it does not run yet. A refused construct costs speed, never a verdict. At this decision it refuses, among others, host code, a `Text` projection, and a record with type arguments built in a row. In the repository project it compares 1484 of 1523 rows and refuses 39, 37 of them host code. Fixtures cover what the corpus does not reach: transitions and facts (`CoreEvaluatorTransitionTests`), examples that run code (`CoreEvaluatorExampleTests`), capabilities (`CoreEvaluatorCapabilityTests`), and a rejection-union value, a landing through a chain of checked aliases and a union case written into a message (`CoreEvaluatorFixtureTests`).
- An example records its evidence in the row that reads it first. The scope check runs its rows in another order than the baseline run and on fewer rows, so a row can read an example first in one and not in the other. That row then differs, and the scope runs as compiled C#. That costs speed, never a verdict. The repository project has no such row.
- On the repository project (cold, Release, 20 logical cores), `trulic compile -v --update-baseline` took 22 s to 26 s with the fast path and the schemata (preparing 2 s). With the full analysis for each variant it took 31 s to 42 s (preparing 11 s to 12 s). With the incremental analysis it takes 24 s to 30 s (preparing 5 s to 7 s), with the same `mutation-baseline.json`. Of 1099 variants, 983 are analyzed incrementally and 116 in full: 85 in a module that declares `transitions`, 31 with a change that is not to a function. On one thread, the incremental analysis of the 983 takes 6.3 s and the full analysis 29.3 s. 1029 variants run on the evaluator, and none falls back to compiled C#.
- `IncrementalAnalysisParityTests` reports a difference when the incremental diagnostics inside the changed function are dropped (17 differences). No variant of the corpus changes what the type checker reports, so the test does not show that the type checker runs on the changed function.
- Sampling, replay, landing pre-falsification and equivalence run on the evaluator too (#1649). The sampler draws its own inputs and maps them to evaluator values in one place (`SampleValues`). A sample the evaluator refuses gets no answer, as it got none from the sampler's own interpreter, which is deleted.
