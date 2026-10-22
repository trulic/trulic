# Module: Trulic.Compiler.Analysis.ObligationPolicy

## Rationale

> Single source of truth for the verification-obligation arithmetic (#42):
> how many distinct happy-path execution traces a function's verify rows
> must collectively exercise, combining the TCC axis with the decision
> table axis, and how a function's happy-path row count is judged against
> that requirement. ComplexityAnalyzer and ContractValidator call the
> functions generated from this module — compiled into Trulic.Compiler
> through the checked-in bootstrap snapshot (ADR-0018). The AST walking
> that produces the inputs (TCC, table complexity) stays in C#; the
> decision arithmetic lives here.

## Unions

### `TraceObligation`

How a function's happy-path verify rows measure up against its
distinct-trace requirement.

- **`Satisfied`**
- **`MissingHappyPath`**
- **`InsufficientTraces`(Required: Integer)**

## Functions

### `pure TccScaledTraces(tcc: Integer): Integer`

Happy-path trace obligation from the TCC axis alone: one trace, plus
one more for every four decision points beyond the first.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Scaling thresholds** _[verified]_
  - `1` == 1
  - `4` == 1
  - `5` == 2
  - `8` == 2
  - `9` == 3

### `pure RequiredTraces(tcc: Integer, hasTables: Boolean, tableComplexity: Integer): Integer`

Required distinct happy-path traces for a function, combining both
complexity axes: a pure decision table (tables at TCC 1) owes one
trace per distinct outcome; a mixed shape owes whichever axis asks
for more; a table-free body owes the TCC-scaled count.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Axis combination** _[verified]_
  - `(1, false, 0)` == 1
  - `(5, false, 0)` == 2
  - `(1, true, 3)` == 3
  - `(6, true, 1)` == 2
  - `(5, true, 7)` == 7
  - `(9, true, 3)` == 3

### `pure JudgeHappyPaths(happyPaths: Integer, required: Integer): TraceObligation`

Judge a function's happy-path verify rows against its requirement.
No rows at all is its own obligation (TRULIC3001) — a body without a
single happy-path verify has nothing guarding it against drift; too
few rows cannot reach the required distinct traces (TRULIC3005).

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Obligation outcomes** _[verified]_
  - `(0, 1)` == TraceObligation.MissingHappyPath
  - `(1, 2)` == TraceObligation.InsufficientTraces(2)
  - `(2, 2)` == TraceObligation.Satisfied
  - `(3, 2)` == TraceObligation.Satisfied

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| accepted survivor | `RequiredTraces` | `RelationalSwap > -> >= #1` | Equivalent: the edit differs only when scaled == tableComplexity, where both branches return the same value (the max() tie). The equivalence check refuses (TRULIC3016) because TccScaledTraces can overflow over the unbounded domain. |

