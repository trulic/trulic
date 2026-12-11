---
status: accepted (one load per scope, the schemata, the seam and the rejection of an interpreter superseded by ADR-0049; the outcome cache stays)
date: 2026-10-16
amended: 2026-11-02
---

> **Superseded in part 2026-12-11 ([ADR-0049](0049-core-ir-evaluator.md), #1649).** A variant of a pure scope runs on
> the Core-IR evaluator, not as compiled C#. Mutant schemata (`MutationSchema`, `MutationSchemaStage`), the
> `IVariantBatchStage` seam and the single-function analysis fast path are deleted; an incremental analysis that gives the
> diagnostics of a full one replaces the fast path. A variant the evaluator does not run,
> and every variant of a scope with host code, runs as compiled C# through `IncrementalVariantRunner`. The outcome cache
> below stays as written.

> **Amendment 2026-11-02 (#1014).** A variant runs over its *scope*: the
> mutated module, every module that imports it directly or through another,
> and every module those import (`MutationScope`). Host C# can call a module
> with no Trulic import, so an extern module whose impl files name a module's
> last name segment as an identifier counts as an importer of that module. Analysis reads one more
> kind of module: an extern that returns `Result<T, E>` gives the error that
> `E` resolves to its `Unexpected` case, so the scope also holds the module of
> each extern that does so for an error of the scope, and what it imports. The variant's analysis
> and landing proofs read the scope alone. Its emit, compile and rows read the
> scope too, except where the scope holds host C#: host C# can name any
> emitted module, so that variant compiles and runs over the whole system,
> and each module outside the scope keeps its baseline analysis, which the
> variant cannot change. Only the rows of that run set judge the variant. The
> batch below is one load per scope. Host code and
> the cache are judged per scope as well. Before this, one extern module
> anywhere sent every variant of the system to the per-variant path, and
> since #922 the root system holds the stdlib's extern modules, so no variant
> of `trulic compile` spliced. Each variant also analyzed, emitted and
> compiled all 33 modules. On 4 cores, a cold full sweep of the root system
> (547 variants, no baseline file) took 1439 s before and takes 109 s after,
> with the server collector (also #1014), and a byte-identical
> `mutation-baseline.json`. A row of a module outside the scope whose subject
> calls a function of the mutated declaration's name no longer counts among
> the variant's oracle rows. It could not reach the variant, so only the
> counts change, except that a variant whose only candidate rows were such
> entangled rows is now Indistinguishable, not NoIndependentOracle. See the
> #1014 PR for the method.

> **Amendment 2026-10-21 (#922).** Mutation is a step of `trulic compile`;
> `compile mutate` and its `--no-cache` flag are removed, so the outcome cache
> is always read. Delete `.trulic/mutation-cache/` to execute every variant
> fresh. The measurements below were taken with `compile mutate`.

# Mutation variants share one load and an outcome cache

ADR-0019 made each variant run emit → compile → load → execute on its own,
and it kept every cache out of variant runs. Issue #1201 measured where
`compile mutate` spends its time. On `src/Trulic.Compiler`, the variant
analysis and the per-variant C# emit cost about 7 s each, the Roslyn compile
of every variant cost most of the rest, and the execution of the rows cost
0.05 s. The run repeats all of that work when nothing changed since the last
run. This ADR records two changes and supersedes the parts of ADR-0019 that
they replace.

## Decision

**One load for many variants (mutant schemata over emitted C#).** The runner
emits the baseline once. For each variant, it emits the variant and compares
the C# with the baseline. When the difference is only in the bodies of static
methods, the variant splices: each changed method `M` gets a dispatcher that
selects `M__mv<id>` when the thread-static `TrulicMutationSchema.VariantSwitch.Active`
is `<id>`, and selects the baseline body when it is 0. All spliced variants go
into one compilation and one load. A batch run sets the switch, runs the rows
that the variant's oracle selects, and sets the switch back to 0. Variants run
in parallel on different threads, so the switch is thread-static.

A variant does not splice, and runs on the per-variant path as before, when:

- the variant emits a different file set or a different method set;
- the difference is outside method bodies (a field initializer, a type);
- the variant's scope has extern host C#. Host code can keep mutable state
  across rows and call any emitted method, and no syntax walk proves that it
  does not, so every variant of such a scope loads on its own;
- a baseline name already contains the copy marker `__mv`, so a copy could
  become an overload of an existing method;
- a changed method is not static, is async, has `ref`, `out` or `in`
  parameters, or contains `yield`;
- static initialization can reach a changed method: a static field,
  property or const initializer, or a static constructor, names it directly
  or through any member of a name it names, transitively. A type name stands
  for its constructors, operators, indexers, instance initializers and base
  types, and the declared type of a static field or property counts, because
  a target-typed `new()` or a conversion runs code without naming it. That
  code runs once per load, so every variant would see one value. The walk
  matches simple names, so it refuses more than it must; that costs speed
  only. Lambdas count, except the row lambdas of the generated verification
  manifest, which only the runner calls.

The splice compares emitted C# text. It does not change `ExpressionEmitter`.
A schema that does not compile costs speed only: every variant then runs on
the per-variant path. Doc comments and Logic Hash stamps are not part of the
comparison.

**Seam.** `IVariantBatchStage` is a second interface beside
`IVariantExecutionStage`. The production stage implements both. A test stage
that implements only `IVariantExecutionStage` keeps the per-variant contract
that the lifecycle tests pin. The defensive wall clock applies to a batch run
the same way as to a per-variant run.

**Variant outcome cache.** The executed rows of a variant are stored under
`<root>/.trulic/mutation-cache/` (gitignored). The key contains:

- the cache format version, `TrulicVersion.ProofCacheKey`, the Roslyn build
  and the .NET runtime;
- the globalization of the process: the Turkish and Lithuanian case
  tailorings and the ICU collation version. Invariant mode,
  predefined-cultures-only mode and another ICU build each change it, because
  a row can pass in one and throw or compare differently in another;
- the transitive Logic Hash of the mutated declaration over the substituted
  module set;
- for each subject of a selected row, `LogicHasher.ComputeSpecifiedHashes`:
  the transitive Logic Hash with the verify, proof, conjecture and example
  blocks of every declaration in the closure included, and the names those
  blocks reference followed. The Logic Hash omits them, and an edited row
  expectation, an edited example that a row reads, or a helper that only a
  row names must miss;
- the selected rows.

A variant whose scope has extern host C# is not cached. Host code can call
any declaration and keep state across rows, so an outcome can depend on what
no key holds, such as the order in which the rows run.

A wall-clock expiry and a run with an error diagnostic are not stored,
because their cause can be transient. A run is stored only when its rows are
exactly the selected rows, each one time. An entry that does not read, that
does not give each field, or whose rows are not exactly the selected rows is
a miss, and the run writes it again. A failed write does not change the result of the
run. Deleting `.trulic/mutation-cache/` empties the cache. The classification,
equivalence check and report do not change: the cache replaces only the
execution of the rows.

## Measurements (#1201)

| Input | Variants | Before | One load | One load + warm cache |
|---|---|---|---|---|
| Dogfood gate (5 projects) | 169 | 127.9 s | 50.9 s | 35.6 s |
| `src/Trulic.Compiler` | 61 | 63.7 s | 22.7 s | 14.7 s |
| `examples/` | 58 | 60.9 s | 17.3 s | 13.9 s |
| `examples/` copied 4 times | 232 | 394.3 s | 109.3 s | 72.7 s |
| `examples/`, one verify row added | 58 | 61.0 s | — | 14.3 s |

The reports are identical to the reports of the per-variant path. The time
that remains is the Trulic analysis of each variant and the per-variant C#
emit that the comparison needs.

## Why not the alternatives

- **Schemata inside `ExpressionEmitter`**: ADR-0019 rejected this because the
  emitter has the highest defect density in the repository. The splice over
  emitted text keeps the emitter as it is, and a variant that the splice
  cannot carry falls back to the path that ADR-0019 specified.
- **Key the cache on the Logic Hash only**: the Logic Hash omits spec blocks,
  so an edited row expectation would replay the old outcome.
- **An interpreter for the rows**: a second semantics for Trulic. The
  measured execution cost is 0.05 s, so the interpreter would remove the
  wrong cost.

## Consequences

- ADR-0019 is superseded in part: "the per-variant stage is emit → compile →
  load → execute" now applies only to a variant that does not splice, and the
  consequence that schemata are "not bought lightly" because they thread
  through `ExpressionEmitter` no longer applies. The proof cache stays out of
  variant runs as ADR-0019 says; the variant outcome cache is a different
  cache with its own key.
- The cache inherits every limit of the Logic Hash name closure that the
  proof cache (ADR-0002) also relies on.
- A host runtime patch outside `RuntimeInformation.FrameworkDescription` is
  the accepted residual, as for the proof cache.
