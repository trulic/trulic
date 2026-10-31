# Module: Trulic.Compiler.Analysis.ObligationPolicy

## Rationale

> Single source of truth for the happy-path obligation of a function
> (#302, #1278): every outcome of every recorded decision in its body has
> evidence that meets the obligation, whoever's row took it, and a public
> function also owes one verify row of its own, because it is API surface
> and its page needs a worked example. A private function owes none when
> rows that run it take its outcomes. ContractValidator asks the judgement
> before any row runs, and the outcome-obligation rule after the rows ran,
> through the functions generated from this module and compiled into
> Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).
> Which outcomes are untaken is measured in C# by source coverage; the
> judgement lives here.

## Unions

### `HappyPathObligation`

What a function's verify rows leave owed.

- **`Satisfied`** — Nothing is owed.
- **`MissingHappyPath`** — No row guards the body (TRULIC3001).
- **`UntakenOutcomes`(Count: Integer)** — Outcomes no row, proof or sample takes (one TRULIC3005 each).

## Functions

### `pure OwnRowsOwed(isPublic: Boolean): Integer`

The verify rows a function owes of its own: one for a public function,
none for a private one.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Own rows per visibility** _[verified]_
  - `true` == 1
  - `false` == 0

### `pure JudgeOwnRows(isPublic: Boolean, ownHappyPaths: Integer): HappyPathObligation`

The judgement before any row runs: a function with fewer happy-path
rows of its own than it owes has nothing guarding it.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Own rows before the run** _[verified]_
  - `(true, 0)` == HappyPathObligation.MissingHappyPath
  - `(true, 1)` == HappyPathObligation.Satisfied
  - `(true, 3)` == HappyPathObligation.Satisfied
  - `(false, 0)` == HappyPathObligation.Satisfied
  - `(false, 2)` == HappyPathObligation.Satisfied

### `pure JudgeRun(isPublic: Boolean, rowsThatRanIt: Integer, untakenOutcomes: Integer): HappyPathObligation`

The judgement after the rows ran, over the rows that ran the body,
its own and its callers', and the outcomes whose evidence does not meet
the obligation. A private function no row ran owes one report, not one
per outcome. A public function's missing row of its own is judged
before the run.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Obligation after the rows ran** _[verified]_
  - `(false, 0, 0)` == HappyPathObligation.MissingHappyPath
  - `(false, 0, 2)` == HappyPathObligation.MissingHappyPath
  - `(false, 1, 0)` == HappyPathObligation.Satisfied
  - `(false, 1, 2)` == HappyPathObligation.UntakenOutcomes(2)
  - `(true, 0, 0)` == HappyPathObligation.Satisfied
  - `(true, 0, 3)` == HappyPathObligation.UntakenOutcomes(3)
  - `(true, 2, 0)` == HappyPathObligation.Satisfied
  - `(true, 2, 1)` == HappyPathObligation.UntakenOutcomes(1)

## Trust

No trust entries.

