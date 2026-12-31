# Measure verification work

A parcel fee can have an example and two claims that all use 20 kg.
Count the executions before deciding which check can reuse an answer.
The [verification surfaces](../../CONTEXT.md#compiler-and-runtime) ask different questions.

| Surface | What runs | What the result establishes |
| --- | --- | --- |
| `trulic compile` | Generated C# runs the project's rows. The build checks claims, outcomes, module obligations and mutations. It also explores extra inputs and [looks for limits](../language-reference.md#6108-discover-limits) that no claim states. | The [build verdict](../guide/getting-started/README.md#ci-reports) applies to the whole system. |
| `trulic check` | Checks parse and semantic errors (`--errors-only`) and runs affected or named `verify` examples on the evaluator (with compiled fallback for `extern` or refused rows), reusing unchanged results from `.trulic/check-cache/`. | Quick edit-loop feedback only; omits proofs, exploration, mutation analysis, and docs ([ADR-0118](../adr/0118-focused-cli-checks.md)). |
| Editor | Live verification uses the evaluator for supported pure rows. Idle [mutation checks](../adr/0046-live-editor-mutation-evidence.md) run affected rows in memory. | Local evidence can change after an edit. Only current build evidence can report a survivor. |
| [.NET tests](../adr/0025-test-surface-on-microsoft-testing-platform.md) | The shared executor runs selected compiled rows and marks universal claims as skipped. | Each row answers its own expectation. |
| Compiler CI | Differential tests compare generated C# with the evaluator. Solver controls compare internal answers with Z3. | Disagreement can expose a toolchain error. Agreement cannot establish the business rule. |

## Repeat the comparison

Build once. Use a disposable copy because each command refreshes caches and generated documentation.

```bash
dotnet build src/Trulic.Benchmarks -c Release
bin="$PWD/src/Trulic.Benchmarks/bin/Release/net11.0"
work=$(mktemp -d)
git archive HEAD | tar -xf - -C "$work"
(cd "$work" && dotnet "$bin/Trulic.Benchmarks.dll" --verification-work)
```

Run the command in parentheses again for the unchanged build.
In the copy, change `(10) == 5` to `(11) == 5` in `examples/MutationStrengthened.trulic` and repeat.
Compare the edited result with a fresh copy that has the same edit.
Keep committed mutation baselines in all copies.

For the small case, put the fee module from [the benchmark](../../src/Trulic.Benchmarks/VerificationWorkBenchmarks.cs) beside a `trulic.json` that contains `{}`.
Run `dotnet "$bin/trulic.dll" compile fix` there once. This fills the proof cache.
Copy only the formatted module and `trulic.json` into a fresh directory for each cold build.
Use the same edit.
To exercise counterexample replay, lower the upper limit to 11. The claim fails at 21 kg.

Use separate copies for timing. Run `dotnet "$bin/trulic.dll" compile` in place of the benchmark.
Record the revision, solver mode, budgets, wall time and peak resident memory.
Compare exit codes, diagnostics and the complete generated files.
The benchmark writes aggregate JSON to standard error. The elapsed time includes the counters and the wait for solver workers.
Managed allocation includes the counters and excludes worker processes.

## Read the counts

- `rows` counts executions, including a separate `trace` run after a failure.
  `csharp` and `evaluator` count observable function and transition calls, including nested calls.
  `check` counts value checks separately. Compiled variants can omit call instrumentation. Count their rows even when no calls appear.
  `emit` counts Roslyn emission attempts, including shared assemblies.
- `query` counts solver requests. `internalAttempt` includes fallbacks.
  `internalAnswer`, `solverHit` and `worker` distinguish internal answers, cached Z3 responses and worker dispatches.
  [Cross-check mode](../adr/0047-internal-smt-solver-and-z3-cross-check.md) can send the same request to both engines.
  `outcome` isolates reachability queries.
- `claimHit` and `landingHit` count results the build takes from the proof cache.
  A new proof needs a runtime check (`proofCheck`). A counterexample needs replay (`counterexample`).
  After a proof refusal, `sample` checks [each assertion](../adr/0065-evidence-for-each-sampled-assertion.md).
- `reusedVariants` counts variants in current measurements. `variantHit` counts cached row runs that still need classification.
  [Parity](../adr/0049-core-ir-evaluator.md) compares original rows before the evaluator runs variants.
  An independent row can settle the mutation before a claim or equivalence query runs.
- `scalar` counts calls with one Integer, Boolean or String argument and no supplied capabilities.
  `repeat` counts occurrences after the first per project, phase, target and typed value.
  `exampleOverlap` counts distinct inputs also seen during compiled rows.
  These counts cover original rows, parity, proof checks and samples. They grant no credit across engines.
- In an equivalence sample, `pairs` counts admitted tuples sent to both sides.
  `scalarPairs` covers scalar tuples and payload-free cases with exact comparison, including the scale of a Decimal.
  `repeatPairs` counts repeats within one original and variant pair.
  Preserve the ordered inputs, checks of admission and independent [mutation evidence](../adr/0019-mutation-analysis-native-model.md) when testing reuse.

The proof cache stores claims by module. [Mutation analysis](../language-reference.md#612-mutation-analysis) can reuse a declaration or the rows of a variant.
An edit can invalidate evidence in a caller. The build repeats [exploration](../adr/0098-exploration-budget.md) even for unchanged modules.
A rule in another module can change how many inputs each rule gets from the project budget.

## Compare with reuse off

Repeat the same command in another fresh copy with `TRULIC_VERIFICATION_REUSE=off`.
This disables [reuse within samples and across typed calls in one batch](../adr/0095-reuse-in-samples.md). The proof and mutation caches still apply.
Compare the same cache states. Run both copies with `TRULIC_SMT_SOLVER=cross-check` to check internal answers against Z3.

- `reuse` counts consumers that share a completed call. `avoidedCalls` includes the nested calls they save.
  Each side of a comparison starts fresh. Each assertion of a sampled claim still checks its own expectation.
- `CheckClaims` counts variants for which the build reruns at least one verified claim after the examples.
  `CompareResults` counts variants that reach the equivalence check.
  `StopDistinguished` and `StopEquivalent` count settled variants.
  The other variants stay open after evidence loss, lack of an independent example, a scope limit or an unresolved comparison.
- `variantNeedsVerdictOnly` counts proofs that need no outcome credit on a variant.
  Compare `variantClaim.outcome.query` with the earlier build to measure the requests this saves.
  The project still makes its own outcome queries.

## Compare searches at the same cost

A delivery fee applies from 10,000 for a premium customer before day 30.
Try the threshold on day 29. Change the amount to 9,999, change the status or change the day to 30.
Each change alone removes the fee.

Run the two searches with the same seed and 50 distinct inputs each.

```bash
dotnet run --project src/Trulic.Benchmarks -c Release -- --filter '*ExplorationBenchmarks*'
```

Both searches can draw a boundary value for each parameter.
The independent search draws each parameter separately.
The guided search first tries examples and changes one condition at a time.
The benchmark includes input selection, validation and evaluation.
It measures elapsed time. The [search rules](../adr/0096-exploration-inputs.md) explain what a comparison can establish.

The comparison of both engines on 50 guided inputs includes compilation in the elapsed time.
The 10,000-input runs measure guided search alone and both engines after compilation.
Each engine must give a complete observation of every call and agree on the result, nested calls and source decisions.
See [ADR-0049](../adr/0049-core-ir-evaluator.md) for what agreement means.

## Project budgets

To compare the [allocation rules](../adr/0098-exploration-budget.md), copy `MutationStrengthened.trulic`,
`MutationUnderConstrained.trulic` and `PropertyVerification.trulic` from `examples` into a temporary directory.
Give it a `trulic.json` with `{"formatting":{"indentStyle":"Spaces2"}}`.
Run `trulic compile --update-baseline`. Expect one surviving variant and exit 1.
Keep the baseline for weighted runs. Move it out of the directory for equal runs.
Use a fresh Release process for each run. Keep the proof cache warm.

```sh
trulic compile -v --explore-budget 50 --explore-seed 42
```

Repeat at 1,000, 10,000 and 100,000 inputs. Expect `Double` and `Abs` to reject inputs whose results exceed the integer range.
Count admitted calls separately from proof controls. Check the allocation to the parcel rule with the survivor.
Compare elapsed time and peak resident memory with the same seed. Repeat with `TRULIC_VERIFICATION_REUSE=off`.

Use 50 inputs for a quick check of a selected rule and 1,000 for a local project.
The editor does not start this search on each edit.

## Workspace exploration

The ordinary build uses the evaluator. CI also compares it with generated C#.
The [workspace check](../../.github/ci/explore-workspace.sh) runs both engines on a temporary copy of the committed tree.
This keeps the ordinary build's guide and baselines intact.
The final gate uses seed 42 and up to 1,000 inputs per workspace member.
The nightly run uses its run number as the seed and up to 10,000 inputs per member.

A confirmed defect, claim violation or engine disagreement fails the build.
The check also fails if the whole workspace tries no inputs.
Read the gaps in the log. For example, a rule over a trait can remain unchecked.

The [separate control](../../.github/ci/explore.sh) checks the strengthened parcel rule, the shared rules and weighted settlement.
It must spend all 10,000 inputs on pull requests and 100,000 each night. A gap fails this control.

## Independent compiler controls

A pull request runs a small set with seed 2032. The nightly job runs a larger set with its run number as the seed.

| Control | Pull request | Nightly |
| --- | --- | --- |
| Tariffs, four inputs each | 4 | 8 |
| Malformed modules | 4 | 64 |
| Random claims | 500 | 5,000 |
| Random state machines | 40 | 500 |
| Changed modules to format | 1,500 | 20,000 |
| Changed modules to compile | 1,000 | 50,000 |

The nightly limit is forty minutes and 1 GiB of managed heap per process.
To repeat a nightly run after a Release build, replace 44 with its seed.

```sh
TRULIC_CONTROL_SEED=44 TRULIC_VERIFICATION_REUSE=off DOTNET_GCHeapHardLimit=0x40000000 \
  bash .github/ci/test-suite.sh Trulic.Verification.Tests \
  --filter 'FullyQualifiedName~GeneratedProgramTests|FullyQualifiedName~GeneratedClaimTests|FullyQualifiedName~GeneratedStateMachineTests|FullyQualifiedName~RefundHistoryTests'
TRULIC_CONTROL_SEED=44 DOTNET_GCHeapHardLimit=0x40000000 \
  bash .github/ci/test-suite.sh Trulic.Compiler.Tests --filter 'FullyQualifiedName~GeneratedFormatTests'
TRULIC_CONTROL_SEED=44 DOTNET_GCHeapHardLimit=0x40000000 \
  bash .github/ci/test-suite.sh Trulic.Compiler.Tests.E2E --filter 'FullyQualifiedName~GeneratedModuleTests'
```

A tariff rejects a negative input. At a selected nonnegative input, an independent calculation gives the fee.
Both engines must return that fee before and after format. A proof checks the same point.
The internal solver compares answers with Z3. A refusal or a lost observation fails the control.
The test output identifies the seed, source, input and results. For a wrong fee, try the source without
the match and smaller inputs. Keep the same expected fee and the same observations.
With a limit of 20, a deliberate change from 7 to 8 reduces to input 21.
The control detects the change in one engine or in both.

### Random claims

A random rule reads two `Integer` inputs, a `Decimal` and a `Boolean`. One claim in four repeats its rule and is true.
The internal solver and Z3 must agree on each query, and a run of the rule must confirm the answer.
A conditional with an `Integer` branch and a `Decimal` branch once made the internal solver prove false claims.
The control finds that error with both sets.
The rules have no shapes, text, lists or calls, and their numbers stay far from the `Integer` limits.

### Random state machines

A random machine moves a union, or a record with a state field, between five states. Two of the states hold a value.
Its arrows have guards, checks, payloads and field updates. The record can have a check that reads the state.
Each type is so small that a model in C# tries every input. The model gives the answer to each question:

- Can each arrow and each `otherwise` clause run?
- Does each value fit its type, and does each new record pass its check?
- Does each `forall` claim hold?
- What does each row return?

A proof of a false answer, a failure of a true one or a claim that no tier reads fails the control.
Any other question without an answer does not. An example is a claim that no input reaches.
Both engines must agree on each row. The nightly summary counts the answers.
A proof that ignored the state an arrow leaves once refused valid machines. The control finds that error with both sets.
The machines have no facts, decorated unions, type cases, capabilities, events or generic types.

### Changed modules to format

Each module comes from the repository and has one to three changes. A change adds a `//`, `/* */` or `///` comment,
or replaces a node with another of the same kind. Each kind of node has the same chance.
The formatted module must keep its tree and each comment. Otherwise the format must stop with `TRULIC9002` at a comment.
A failure prints the module without the declarations that it does not need.
This control does not analyze or run the changed modules.

### Changed modules to compile

Each module comes from the documentation, the examples, the emitter snapshots or the test folder `Constructs`, and has one to
three changes. A change replaces a node, or replaces or deletes a token. The new node most often has the same kind and comes
from the same module. One time in ten it is any construct that can stand in the same kind of place.
A module compiles with the examples, patterns and standard library modules that it imports.
A wrong module must get a diagnostic. A module without an error goes through the generated C#, the documentation, the rows and
the proofs. No stage may throw, and each module has two minutes.
A stack overflow ends the test process. The module is then in the temporary folder, in `trulic-changed-module-*.trulic`.
The control does not compile the generated C#. It does not tell whether a diagnostic is the right one.
The pull request set is a smoke test. A rare crash needs the nightly set.

The control fails when no valid module holds a construct of the language. Add the construct to a module in `Constructs`.
The control leaves out the constructs that no valid module can hold, such as `is` in an expectation and a pattern for a list.

The nightly summary shows how far each construct went. It counts the modules where a change replaced or deleted that construct, and
how many of them were refused, compiled, ran a row or got an answer to a claim. A zero shows a construct that the control does
not test at that stage. A count does not show that the row or the claim read the changed construct.

### Refunds after capture

Start with 100 captured and zero refunded. Try all 14 histories of one to three refunds of 40 or 60.
Count only successful refunds. Their sum must stay at or below 100.
A rule that checks each refund against 100 accepts 60 twice. This is the shortest failure.
The generated implementation repeats it from the initial payment.
A rule that adds the prior refunds passes all 14 histories. Both engines complete all 34 steps.
After a refund of 60 and a rejected refund of 60, a refund of 40 still succeeds.
The first rule stores only the captured amount and status. A check on that state cannot see earlier refunds.
Once the state records the sum, the original guard fails the one-step proof with `TRULIC3020`.
With the corrected guard, the proof confirms that the updated sum stays between zero and the capture.
The search makes no claim about longer histories.
