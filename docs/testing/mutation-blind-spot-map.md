# Mutation blind-spot map

**Two mechanisms answer to the word "mutation" in this repo, and their blind
spots are different in kind.** Establish which one a claim is about before
reading the claim. ADR-0019 fixes the convention: *"mutation baseline" without
qualification refers to #337* — Stryker.NET over the compiler's C# — *not* to
the native mutation step of `trulic compile` over `.trulic` logic.

This is the **cannot generate the input** axis of
[the unfalsifiable-surface taxonomy](unfalsifiable-surface-taxonomy.md). Ask its
question of every entry below; AGENTS.md § Testing guidelines states it.

| | Stryker.NET | `trulic compile` mutation |
|---|---|---|
| Mutates | C# source of `Trulic.Compiler` and `Trulic.Runtime` | dogfooded `.trulic` modules |
| Runs | `mutation.yml`, on the triggers derived below | a step in `dotnet-tests.yml`, on the triggers derived below |
| Can fail the build | the whole compiler score has a floor; the hosted aggregate also refuses incomplete runs; Runtime fails only on an invalid report | yes, in the two modes derived below (AGENTS.md § Dogfooding states the policy) |
| Catalog | Stryker's, at `"mutation-level": "Standard"` | `MutationOp`, a closed union (ADR-0019) |
| Published as | the README badge and per-shard table; separate Runtime report artifact | per-declaration diagnostics; no badge |

The compiler floor applies to the scope named beside the badge, not to the repository as a whole.

Both halves of that row are derived. These are the conditions under which the
compiler aggregate refuses to publish its badge and table, keyed by the mode its annotation names, read
from the aggregate adapter's C# syntax tree — as far as that reading reaches, which
`MutationBlindSpotMapTests.StrykerFailModes` states:

<!-- derived:stryker-fail-modes begin -->
- `matrix-result` → `!Policy.MatrixComplete(baseline)`
- `shard-reports` → `!Policy.ShardsComplete(shardCount, ExpectedShards, reportCount, artifacts.SetEquals(Targets.Select(t => "mutation-report-" + t.Shard)))`
- `scored-mutants` → `!Policy.HasScore(scored)`
- `readme-markers` → `!Policy.MarkersComplete(absent.Length)`
- `score-floor` → `Policy.FloorFault(faults.Count, score ?? 0, floor)`
<!-- derived:stryker-fail-modes end -->

A run raising any of them fails the aggregate job, annotates each mode it raised,
and leaves the README badge at its previous accepted value. `score-floor` is
raised only for a complete run; incomplete runs receive no score verdict.
`shard-reports` counts the
shards that SCORED, not the shards that uploaded: a report whose mutants all
came back `CompileError` fills a slot in the expected count while its subtree
went unmeasured. `readme-markers` is the surface rather than the measurement: a
rewrite spans one pair's start to its end, takes the first match, and the two
rewrites run in sequence — so a pair is not one place to write once a half is
gone, an order is reversed, the two pairs run through each other, or a marker's
halves occur twice, and a run can measure the whole tree and have nowhere to put
the answer. The last of those is the one that MATCHES rather than failing to,
whether the second pair sits beside the first or inside it: the rewrite would
refresh one block and leave the other standing, publishing two numbers for one
claim. So the aggregate counts the delimiters and not the matches — a non-greedy
pattern reads `start start end end` as one well-formed pair — and
`MutationBlindSpotMapTests` asks the same of the committed `README.md` at edit
time, because a file that lost its surface would otherwise merge and freeze the
badge with only a run-summary annotation to say why.

The Runtime job applies a different publication rule. Its validator fails the
job on an invalid report, and the artifact upload uses `if: always()` so the
rejected report remains available for inspection.
`WorkflowMutationHonestyTests.RuntimeMutationJob_UsesItsOwnHonestReportPath`
holds the producer, validator, and upload order and the upload settings against
the workflow.

What they do share is the shape of their limits. Both derive edits from source
that exists, so neither can mutate an absent arm or a paragraph, and the section
below applies to both even though it is filed under Stryker. Between them they
also leave whole projects untouched, listed further down. Their coverage is not
complementary, and adding the two together does not make a whole.

## What the published score means

<!-- derived:badge-sentence begin -->
The badge scores `Trulic.Compiler`'s C# against the unit suite `Trulic.Compiler.Tests`
alone, so it is a floor on assertion quality rather than a measure of how much of the repo is pinned.
<!-- derived:badge-sentence end -->

That sentence is quoted verbatim beside the badge in `README.md`, and
`MutationBlindSpotMapTests` holds both halves: the two copies identical, so
neither can drift from the other, and the names this block states — the mutated
project and the suites judging it — as an exact set against
`stryker-config.json`, so a scope wrong in both copies at once fails rather than
agreeing with itself, and a name the config does not set fails rather than
riding along. What the sentence draws from those names and no gate re-takes is
the reading: that a number so scoped is a floor rather than a measure.
The error runs in the understating direction. The consequences a reader cannot
recover from the number:

- A mutant that only the E2E, verification, LSP, CLI or testing-harness suites
  kill still counts against the score. `test-projects` names one project, and
  a full local run and each hosted shard run against it.
- The badge excludes every other project. The separate Runtime baseline measures
  `Trulic.Runtime` and publishes its report as a distinct workflow artifact.
- Raising the score and pinning more behaviour are different acts. The deep
  all-suites sweep, where a mutant must survive every suite, does not fit a
  hosted runner's six-hour limit and is a local overnight run (CONTRIBUTING,
  § Mutation Testing).
- The hosted number covers every shard the matrix declares, or it is not published at
  all: a run that lost a shard raises one of the modes above, fails its
  aggregate job and leaves the badge alone, so the ratio is never taken over a
  subset (`WorkflowMutationHonestyTests`). What that costs the reader is
  freshness, and the caption beside the badge in `README.md` is where it is
  said, because that is where the number is read.

## Stryker: the measured set

The mutated project, the suite that judges it, the catalog depth, the score
threshold and the exclusions, as `stryker-config.json` states them:

<!-- derived:stryker-scope begin -->
- `project` → `Trulic.Compiler.csproj`
- `test-projects` → `src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj`
- `mutation-level` → `Standard`
- `thresholds.break` → `65`
- `mutate` → `!**/obj/**/*.cs` `!**/bin/**/*.cs` `!**/*.g.cs` `!**/*.Generated.cs`
<!-- derived:stryker-scope end -->

The Runtime baseline uses a separate configuration and report:

<!-- derived:runtime-stryker-scope begin -->
- `project` → `Trulic.Runtime.csproj`
- `test-projects` → `src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj`
- `mutation-level` → `Standard`
- `thresholds.break` → `0`
- `mutate` → `!**/obj/**/*.cs` `!**/bin/**/*.cs` `!**/*.g.cs` `!**/*.Generated.cs`
<!-- derived:runtime-stryker-scope end -->

The compiler baseline measured source
`5701355a27d3618099af0bfed8e0db34489bbaa2` with Stryker.NET 4.14.2 and the
compiler unit suite. Six reports produced 14,262 detected of 20,489 scored
mutants (69.6081%). Three reports ran on GitHub/Linux and three on local/Windows,
so this is mixed-platform evidence rather than a successful hosted run or a
repeatability interval. All 588 timeouts count as detected; treating every one
as survived gives 66.7382%. The initial 65% floor preserves that conservative
sensitivity margin.

Representative survivor triage found missing lifecycle, emitted-output,
formatter-boundary, and diagnostic/output assertions. One ineffective git-root
fixture was repaired with an executed red proof. Other sampled survivors remain
in the score; no exclusion or ignore was added to raise it.

The initial baseline at `6c26a7cad276863956604d517bbeacfa185974fc`, run on
2026-09-08 with Stryker.NET 4.14.2, produced
1,383 Runtime mutants. It killed 772, timed out 13, left 188 surviving and
171 uncovered, rejected 73 at compilation, and ignored 166 covered block
removals. The measured score was 68.62%: 785 detected of 1,144 scored mutants.
The command used `stryker-runtime-config.json`; Stryker reported 6,564 tests.
The direct suite run executed 6,612 cases. This record does not infer why those
two tools report different test counts.

Mutant 859 changed the prefix result from `-1` to `+1`.
`TextCodePointOrderTests.Order_PutsAPrefixBelowTheStringThatExtendsIt` failed
against that exact edit and passed after the source was restored.

`CompareText` contains 36 mutants: 28 killed, two timed out, three survived,
and three covered block removals were ignored by Stryker's already-covered filter.
The survivors are 844 at line 69, 858 at line 75, and 874 at line 94. For 844,
both minimum arms return the same value when their inputs are equal. For 858,
equality has already returned before the changed branch is reached. For 874,
initially unequal decoded points
remain unequal. Equal points can arise only after the scan backs over a shared
unpaired high surrogate. Advancing then returns to the known different UTF-16
units, so the decoded points cannot be equal. These remain reported survivors;
the comparison contract belongs to [ADR-0032](../adr/0032-string-orders-by-code-point.md).

### Focused binder investigation, 2026-11-03

The local Windows investigation selected `Analysis/Binding/WholeNumberConstants.cs`
and `Analysis/Binding/ResultFlow.cs` at source
`49c778a4862b6f46fba1bb7a68b7c937fe5427be`, with SDK 10.0.400 and four workers.
Stock Stryker.NET 5.0.0 and 4.14.2 generated mutations across the compiler and
entered slow compilation rollback. Both attempts were interrupted, not proven
unable to finish. [PR #1017](https://github.com/trulic/trulic/pull/1017) records
successful 5.0.0 runs with this SDK on the earlier compiler source; the first
commit that worsened rollback was not isolated.

The pinned upstream `CsharpMutationProcess` instruments and compiles before
applying its file filter. A local patch skips fully unselected files before
instrumentation, retains their original code for compilation, and preserves
partial-file selection. Three regression cases fail without the patch;
65 adjacent upstream tests pass with it. The patch is a local artifact, not a
released tool or a change to the repository's tool manifest.

The patched runner completed the two-file sweep against the compiler unit
suite: 20 killed, seven timed out, 19 survived, 15 lacked coverage, 53 failed
compilation, and 11 were ignored. Its unmutated baseline had 74 failures,
which Stryker excluded from mutation judgments. These are scoped findings,
not a new project score or a clean-suite claim.

`WholeNumberConstantsTests` pins exact integer values, arithmetic classification,
and the requirement that every result path be constant. The sweep's surviving
`All`-to-`Any` edit was applied directly to demonstrate those assertions red;
the source was restored before the passing regression run.
A repeat using those tests killed all 16 valid constant-folding mutants; six
mutations failed compilation.

`ResultFlowTests` checks complete result metadata and reconstructed types across
five builders and three outer container arrangements. It also checks callback
selection and the distinction between result branches and predicate branches.
`ResultFlowE2ETests` compiles and executes both paths through six list builders
and two outer container arrangements, and checks the complete nested-type
disagreement diagnostic. Removing a wrapping layer made both owner and
diagnostic assertions fail before the passing run with restored source.
The owner-only repeat killed 42 mutants, timed out on two, and left one
survivor; 47 mutations failed compilation and 11 were ignored. The expanded
metadata and callback cases killed all six corresponding surviving edits.

The reserved-name guard's `&&`-to-`||` mutant is equivalent under the current
catalog: only `map` has a `LambdaList` result in `IntrinsicCallPolicy.trulic`,
and `IntrinsicMemberCalls` reserves `map`. The remaining checks therefore
reject every newly admitted name. This is source inspection, not a permanent
equivalence gate; the mutant remains in the score.

Logs, configs, reports, the upstream patch, and TRX evidence remain under the
ignored local directories `StrykerOutput/binder-focused-20261103/` and
`StrykerOutput/early-file-filter-fix/` in the original checkout, and
`StrykerOutput/result-flow-expanded/` and `artifacts/mutation-investigation/`
in the temporary worktree. The sweeps and upstream checks are one-off evidence;
the regressions belong to the compiler tests, and CI does not run the local
tool patch. These checks exposed coverage gaps, not a confirmed compiler bug.

Stock Stryker.NET 5.1.0 completed the same two-file sweep at source
`585ce7d91d9f7c3e67d9164b2d3add70b72f2ce2` on 2026-11-11, with four workers,
in 63 minutes. It killed 58 mutants, timed out on two, and left one survivor;
62 mutations failed compilation and two were ignored. Whole-project mutation
and compilation took three minutes, so the local patch is no longer needed.
This is one local Windows run, not a repeatability interval.

### Hosted fallback

The hosted fallback runs only by manual dispatch:

<!-- derived:stryker-triggers begin -->
- `on` → `workflow_dispatch`
<!-- derived:stryker-triggers end -->

Every mutation job checks out the dispatch's selected commit. A branch or tag
dispatch measures and reports that commit, but only a dispatch of `main` may
update the README. The update uses an ordinary push, so it fails if `main`
advanced after the measured commit.

The manual hosted fallback is not known to complete. In run `35087624753`, the
analysis and codegen-core jobs reached the configured four-hour limit. Only
three of six shards produced scored reports, and the aggregate rejected the
incomplete run. The workflow keeps the 240-minute limit and splits those two
subtrees by file name instead: eleven analysis shards and five codegen-core
shards, twenty shards in all.

`project` alone overstates what runs. `mutation.yml` records a single
full-project job killed at exactly the runner's six-hour limit with no report
written, so the baseline is sharded by source subtree instead — and those shard
globs are a hand-written list, which nothing about the project's shape keeps in
step with it. These are the subtrees of `Trulic.Compiler` they reach:

<!-- derived:stryker-subtrees begin -->
`Analysis` · `Ast` · `CodeGen` · `Config` · `Diagnostics` · `Docs` · `Formatting` · `Syntax`
<!-- derived:stryker-subtrees end -->

Today the shards divide between them every `.cs` file of the project that the
`mutate` exclusions above leave in place: each such file belongs to exactly one
shard. The bootstrap snapshot under `Generated/` is absent because those
exclusions remove it by name, not because the matrix forgot it. Both ways out of
that arrangement cost something. A file added to the project falls inside
`project` and outside every shard until someone edits the matrix, and goes
unmutated while the badge still reads `Trulic.Compiler`. A file that two shards
both claim — one dropped exclusion is enough — has its mutants counted twice,
because the aggregate sums every shard's report.

Neither gate names these projects at all:

<!-- derived:neither-catalog begin -->
`Trulic.Analyzers` · `Trulic.Benchmarks` · `Trulic.SourceGenerator` · `Trulic.Testing`
<!-- derived:neither-catalog end -->

## Stryker: what it cannot reach

Judgement, not derivation. Each entry names the case that established it. The
first two are properties of deriving edits from existing source, so they hold of
the native mutation step equally.

**No mutant of an arm that does not exist.** Tier 5 of #793: the binder could
type no built-in constructor call, so `d + CalendarDuration.Months(n)` passed
analysis and failed Roslyn. Mutating the analyzer's operand guard is
killed by the existing parameter-based tests, and the missing case has no code
to mutate — a fault whose signature is *absence* is invisible to an operator
that edits what is present. #846 states the general form: a sweep whose mutation
set comes from the implementation certifies that implementation's blind spots
rather than probing them.

**No mutant of a paragraph.** A behavioural claim that exists only as prose has
no executable counterpart to edit, so no score moves when it becomes false
(#865). This map is subject to the same rule, which is why its measured half is
derived and its judgement half says so.

**A sibling assertion can kill the mutant while the composed claim stays
false.** Mutating `Between` to keep the time of day *is* killed by
`CalendarShiftLawTests.ASpan_IgnoresTheTimeOfDay`, so the line reports as
covered — while "the round trip is the inverse of `plusClamping`" was false for
every `LocalDateTime` receiver with a non-midnight clock. Both halves were measured;
their composition was not. This is the entry that matters most, because it is
the case where a *high* score is actively misleading rather than merely
incomplete.

## Native mutation: the derived catalog

The native catalog is a closed union, and these are its members:

<!-- derived:mutation-op begin -->
`ArgumentTransposition` · `ArithmeticSwap` · `ArrowGuardEdit` · `ArrowReorder` · `ArrowTargetSwap` · `BooleanConnectiveSwap` · `CollationCapabilityElision` · `CheckOperandDrop` · `ConditionNegation` · `GuardDeletion` · `IntrinsicCallReplacement` · `MatchArmResultStep` · `NegationRemoval` · `ParameterTransposition` · `RejectionKindSwap` · `RelationalSwap` · `RoundingDigitStep` · `RoundingModeFlip` · `TableCellFlip` · `VariantValueStep`
<!-- derived:mutation-op end -->

What each one edits is stated once, on the member itself in
`src/Trulic.Compiler/Analysis/Mutation/MutationOp.cs`, and the rationale for the
union being closed is ADR-0019. Neither is restated here.

The gate that consumes it is the mutation step of the per-pull-request
`trulic compile`, once over the whole system, against the root
`mutation-baseline.json`. A project the baseline names a module of is
ratcheted, and a module of it the baseline does not name is new to the ratchet
and strict. A project the baseline names no module of is strict, so any
indistinguishable variant fails:

<!-- derived:mutate-gate begin -->
- `ratcheted` → `Trulic.BuildTools` `Trulic.Cli` `Trulic.Compiler` `Trulic.Lsp` `Trulic.Verification` `Trulic.Verification.Execution`
<!-- derived:mutate-gate end -->

Its workflow answers to these triggers:

<!-- derived:gate-triggers begin -->
- `on` → `pull_request` `push` `workflow_dispatch`
<!-- derived:gate-triggers end -->

Trigger keys are not the whole story, and the two qualifications are worth
knowing before reading "per pull request" as universal: `push` is
branch-filtered to `main` in `dotnet-tests.yml`, so a push to a feature branch
runs nothing and the pull request from it is what gates; and the `trulic` job
that carries the step is guarded `if: github.event.pull_request.draft == false`,
so a draft pull request runs no mutation gate either. The job builds with
`--update-baseline` and then diffs `mutation-baseline.json`, so a pull request
that changes a declaration's logic or rows without committing a new baseline
fails too. Neither qualification is derived here — the trigger keys
are, and the rest is in `dotnet-tests.yml`.

## Native mutation: what it cannot derive

Judgement again. #755 measured one brownfield adoption where every edit that
fired was a binary-operator or a rounding-mode swap, and added argument and
parameter transposition, rounding precision steps, variant steps in value
positions and guard deletion. #1374 added an operand dropped from a `check`,
a negated branch condition, a flipped `true` or `false` written as a result, a
removed sign and an `Integer` product turned into a sum. What follows is what
the catalog still leaves alone, each by decision (ADR-0019, amendments
2026-10-30 and 2026-11-13).

**Numeric literals.** No numeric literal is edited, so a domain constant
embedded in an expression (`* 100.0`, `- 100.0`) is unperturbed. A negative
literal such as `-5` is a unary `-` over a literal, and its sign is not removed
either. A literal edit is killed by almost any row and says little; a
relational swap already probes the boundary a literal draws.

**String literals.** No string literal is edited. A returned literal is
killed by any row that reaches it, and a compared literal (`code == "VIP"`) is
probed by the swap of its `==` or `!=`, which any row that reaches it kills.

**A Boolean or union value read from a name, a field or a call.** Only a
written `true` or `false` flips, and only a written variant steps.
`return customer.Active`, `Notify(c, flag)` and `let vip = IsVip(c)` derive no
edit of the value they pass on; the edits inside the callee or the expression
that computes it are what a row must show.

**A `Decimal` product whose divisor is not proven non-zero.** Its only edit,
`*` to `/`, is refused by analysis (TRULIC2053), so the variant leaves the
denominator and no row is asked for. An `Integer` product swaps to `+`
instead, because its `/` would change its type.

**A transposition that is not adjacent, or crosses a type.** Only two adjacent
arguments or parameters of one declared type swap. `F(a, b, c)` never swaps `a`
and `c`, and a `Money` beside a `Decimal` never swaps, because that edit would
not compile. A pair the function reads symmetrically, up to the order of the
operands of `==`, `!=`, and of `+` and `*` over numbers (`a + b`), declines,
because its swap is the original. An operand that calls a function keeps its
place: the calls run in order and the first rejection wins, so
`Risky(a) + Risky(b)` still swaps, and so does `Sum(Risky(n), Risky(m))` into
a symmetric `Sum`. An imported callee is read through its own
module. Symmetry the generator cannot see (`a && b`,
`a == "x" || b == "x"`, a check that makes two values equal) still derives the
edit. An indistinguishable edit needs a row; the baseline has no human
acceptance path. A pair the body binds again (a `let`, a lambda
parameter, a match binding of either name) declines. A receiver call
(`p.Diff(q)`) swaps its receiver as the first argument. Two fields of one type
in a positional variant constructor and the parameters of a transition derive
no transposition.

**One wrong variant, not every one.** A variant step takes the next declared
variant with the same payload shape, not each sibling, so a ten-variant union
derives one edit at each site. A row that pins the site kills that edit; a row
that pins only some of the wrong answers is not told apart.

**An `if` forced to one branch.** No `if` is forced true. Each condition
construct takes its own edits:

| Construct | Edits |
| --- | --- |
| `if` without `else` | removed with its body (forced false) |
| `if` with `else`, statement or expression | negated, when its condition holds no comparison, connective or negation |
| match arm `when g` | dropped (forced true) |
| transition arrow `when g` | dropped (forced true) and negated, whatever `g` holds |

A negated condition is told apart by one row on which the two branches give
different results. That is a one-sided guarantee: no edit forces each branch,
so a row on each side is not required, and a branch that no row takes is the
outcome obligation's finding (TRULIC3005). Keeping an `if`'s body while
removing its condition is not derived, because a row on the happy path almost
always kills that edit. A guard the compiler requires (TRULIC2053, an
unguarded divisor) is rejected by analysis when deleted, which is the compiler
defending it.

## What holds this map, and what does not

The distinction is the point of the file, so it is stated rather than implied.

**Gated.** Every marker block above is re-derived from its owner by
`MutationBlindSpotMapTests` and compared as an exact set: the operator list
against `MutationOp` by reflection; `project`, `test-projects`,
`mutation-level`, `thresholds.break` and `mutate` against
`stryker-config.json` and `stryker-runtime-config.json`;
the trigger set, the subtree list and the
aggregate's fault modes — each mode against the condition guarding it — against
`MutationReportAdapter.cs`; the gate's own triggers, its two modes and their projects
against `dotnet-tests.yml`; the
unmeasured-project list against the source-carrying, non-test projects under
`src/` less what each gate names; the badge sentence against the copy in
`README.md`, whose links are checked to resolve; and that same file's marker
pairs, one writable block per marker the aggregate names, counted by delimiter. Separately, the shard globs are
swept against every `.cs` file of the mutated project that the `mutate`
exclusions leave in place: each such file must be reached by exactly one shard,
so a file outside every shard goes unmutated silently and a file inside two is
counted twice in the published score, and both fail. Those globs are matched by
DotNet.Glob, the library Stryker's own `FilePattern` parses with, so the sweep
reads them the way the tool that runs them does — for the Stryker this tree
pins, which is itself asserted: the two version pins are held as a pair, and
moving one alone fails naming the other. Widening either catalog without
touching this file fails that class.

**Cited, not gated.** The reasons — the six-hour limit, why the baseline is
sharded, what each operator edits — point at `mutation.yml`, `MutationOp` and
ADR-0019 by name. The publish rule above is split between the two: its fault
modes are the derived block, and what the run then DOES about them — fail the
aggregate job, annotate each mode, leave the badge alone — is held by
`WorkflowMutationHonestyTests`, which runs the production adapter over
synthetic shard reports rather than reading it. That class also states the three
GitHub-owned facts no offline test can take, the cancellation leg among them, so
the bound on the rule is enumerated there and cited here rather than restated.

**Neither, and knowingly so.** Three gaps are worth naming, because each one
looks covered:

- *An operator widened in place.* The member set is what is compared, so if
  `RoundingModeFlip` learned to edit the digit count, nothing here would go red
  and this file's rounding entry would be quietly false. `MutationOp`'s own doc
  comment holds that line by convention — a new edit kind is a new member — and
  a new member does fail the comparison.
- *The `README.md` claims this map moved.* The native mutation guarantee and the
  closing caveat were both corrected against this file, and neither correction
  is gated: a claim that exists only as prose has no executable counterpart to
  edit, which is this file's own "no mutant of a paragraph" entry pointed at the
  README, and a substring pin on prose is the vacuous shape argued against
  throughout. Part of the pointer is held: the README's copy of the badge
  sentence is compared against this file, and every relative Markdown link in it
  must resolve — so a reference to a file that no longer exists fails. What is not
  held is which file a link points AT: retargeted from this map to another
  document that does exist, it still resolves and nothing notices.
- *Every "what it cannot reach" entry.* Each is judgement, tied to the case that
  established it and to nothing that re-runs. That is deliberate: those claims
  are the smaller, stabler half, and the alternative — a hand-kept list of fault
  classes maintained beside a catalog that moves — is the failure #846 warns
  about. It sits beside `output-validation-inventory.md` and
  `harness-altitude-audit.md` for the same reason, and
  [the taxonomy](unfalsifiable-surface-taxonomy.md) records that decision per
  axis rather than leaving each file to argue it alone.

Refs #864, #755, #846, #865, #793, ADR-0019, ADR-0013.
