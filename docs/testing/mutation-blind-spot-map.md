# Mutation blind-spot map

**Two mechanisms answer to the word "mutation" in this repo, and they share no
blind spots.** Establish which one a claim is about before reading the claim.
ADR-0019 fixes the convention: *"mutation baseline" without qualification refers
to #337* — Stryker.NET over the compiler's C# — *not* to native `compile mutate`
over `.trulic` logic.

| | Stryker.NET | `compile mutate` |
|---|---|---|
| Mutates | C# source of `Trulic.Compiler` | dogfooded `.trulic` modules |
| Runs | `mutation.yml`: weekly cron and `workflow_dispatch`, with no push or pull-request trigger | a step in `dotnet-tests.yml`, on every pull request |
| Can fail the build | not on the score (`thresholds.break` below); the aggregate job fails only when *no* shard produced a scored report at all | yes: a Logic-Hash ratchet on `Trulic.Verification`, `Trulic.Verification.Execution` and `Trulic.Compiler`, strict refusal of any indistinguishable variant on `Trulic.Cli` and `Trulic.Lsp` |
| Catalog | Stryker's, at `"mutation-level": "Standard"` | `MutationOp`, a closed union (ADR-0019) |
| Published as | the README badge and per-shard table | per-declaration diagnostics; no badge |

The published number gates nothing. The gate publishes no number.

## What the published score means

**The badge scores `Trulic.Compiler`'s C# against the unit suite alone, so it is
a floor on assertion quality and not a measure of how much of the repo is
pinned — the error runs in the understating direction.**

Three consequences a reader cannot recover from the number:

- A mutant that only the E2E, verification, LSP, CLI or testing-harness suites
  kill still counts against the score. `test-projects` names one project, and
  the weekly baseline runs each shard against it.
- Every other project is outside the measurement entirely. `TrulicCalendar` and
  `Zone` — the whole time model's runtime — live in `Trulic.Runtime`, which
  neither gate touches.
- Raising the score and pinning more behaviour are different acts. The deep
  all-suites sweep, where a mutant must survive every suite, does not fit a
  hosted runner's six-hour limit and is a local overnight run (CONTRIBUTING,
  § Mutation Testing).

## Stryker: the measured set

The mutated project, the suite that judges it, the catalog depth, and the score
threshold, as `stryker-config.json` states them:

<!-- derived:stryker-scope begin -->
- `project` → `Trulic.Compiler.csproj`
- `test-projects` → `src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj`
- `mutation-level` → `Standard`
- `thresholds.break` → `0`
<!-- derived:stryker-scope end -->

`project` alone overstates what runs. `mutation.yml` records a single
full-project job killed at exactly the runner's six-hour limit with no report
written, so the baseline is sharded by source subtree instead — and those shard
globs are a hand-written list, not a partition of the project. These are the
subtrees of `Trulic.Compiler` they reach:

<!-- derived:stryker-subtrees begin -->
`Analysis` · `Ast` · `CodeGen` · `Config` · `Diagnostics` · `Formatting` · `Syntax`
<!-- derived:stryker-subtrees end -->

Today that is every directory of the project carrying source Stryker's own
`mutate` excludes leave in place. The bootstrap snapshot under `Generated/` is
entirely `*.g.cs`, so configuration excludes it rather than the matrix
forgetting it. A directory added to the project, though, would be inside
`project` and outside every shard until someone edits the matrix.

Neither gate names these projects at all:

<!-- derived:neither-catalog begin -->
`Trulic.Analyzers` · `Trulic.Benchmarks` · `Trulic.Runtime` · `Trulic.SourceGenerator` · `Trulic.Testing`
<!-- derived:neither-catalog end -->

## Stryker: what it cannot reach

Judgement, not derivation. Each entry names the case that established it.

**No mutant of an arm that does not exist.** Tier 5 of #793: the binder could
type no built-in constructor call, so `d + CalendarDuration.Months(n)` passed
`compile check` and failed Roslyn. Mutating the analyzer's operand guard is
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
`ASpan_IgnoresTheTimeOfDay`, so the line reports as covered — while "the round
trip is the inverse of `plusClamping`" was false for every `DateTime` receiver
with a non-midnight clock. Both halves were measured; their composition was not.
This is the entry that matters most, because it is the case where a *high* score
is actively misleading rather than merely incomplete.

## `compile mutate`: the derived catalog

The native catalog is a closed union, and these are its members:

<!-- derived:mutation-op begin -->
`ArithmeticSwap` · `BooleanConnectiveSwap` · `NegationRemoval` · `RejectionKindSwap` · `RelationalSwap` · `RoundingModeFlip` · `TableCellFlip`
<!-- derived:mutation-op end -->

What each one edits is stated once, on the member itself in
`src/Trulic.Compiler/Analysis/Mutation/MutationOp.cs`, and the rationale for the
union being closed is ADR-0019. Neither is restated here.

## `compile mutate`: what it cannot derive

Judgement again. #755 holds the run behind it: across one brownfield adoption,
every distinct edit that fired was a binary-operator or a rounding-mode swap.
What follows describes the catalog as it stands. Whether any of it changes is
#755's question, and nothing here depends on the answer.

**Argument transposition.** The sharpest case, because the score is not merely
incomplete there — it is perfect and wrong. `Nrr(startMrr, expansionMrr,
contractionMrr, churnedMrr)` subtracts the last two, so transposing them in the
signature, the body or a row leaves every verification green — and in #755's run
it scored a perfect distinguishing ratio anyway. ADR-0013 requires named-record
construction at two or more payload fields precisely because the positional form
reintroduces this fault class, and `verify` rows are positional at every arity
(#748), so a row cannot detect a transposition in the function it specifies.

**Rounding precision digits.** `RoundingModeFlip` edits the mode and never the
digit count. In the same adoption, `to 2` versus `to 0` is öre versus krona, and
two functions in one module floor to different precisions side by side.

**Union-variant substitution in a value position.** `RejectionKindSwap` covers
rejection kinds within a declared closed set; a closed union returned as a
*value* gets no variant derived. Wave 9's `CappedAtMax` branch had no row at all
and was found indirectly, through a surviving arithmetic swap.

**Numeric literals and guard deletion.** No literal is edited anywhere, so a
domain constant embedded in an expression is unperturbed; and no guard is
removed, which matters here specifically because TRULIC2053 refuses an unguarded
divisor — a guard may exist only to satisfy the compiler, with no row proving it
does anything.

## What holds this map, and what does not

The distinction is the point of the file, so it is stated rather than implied.

**Gated.** The four blocks above are re-derived from their owners by
`MutationBlindSpotMapTests` and compared as exact sets: the operator list
against `MutationOp` by reflection; `project`, `test-projects`,
`mutation-level` and `thresholds.break` against `stryker-config.json`; the
subtree list against `mutation.yml`'s shard globs, which are themselves compared
against the project's own directories; and the unmeasured-project list against
the source-carrying, non-test projects under `src/` less what each gate names.
Widening either catalog without touching this file fails that class.

**Cited, not gated.** Trigger, scheduling and gate-mode claims point at
`mutation.yml` and `dotnet-tests.yml` by name; the operator semantics point at
`MutationOp` and ADR-0019.

**Neither.** Every "what it cannot reach" entry is judgement, tied to the case
that established it and to nothing that re-runs. That is deliberate: those
claims are the smaller, stabler half, and the alternative — a hand-kept list of
fault classes maintained beside a catalog that moves — is the failure #846
warns about. It sits beside `output-validation-inventory.md` and
`harness-altitude-audit.md` for the same reason.

Refs #864, #755, #846, #865, #793, ADR-0019, ADR-0013.
