# Module: Trulic.Compiler.Analysis.IntegerRangePolicy

## Rationale

> IntegerRangeAnalyzer supplies range facts from the bound operand and the
> literal. This policy refuses a literal the runtime cannot represent and
> retains advisory diagnostics for representable dead constraints.

## Unions

### `RangeJudgment`

- **`Accepted`**
- **`Unrepresentable`**
- **`DeadBoundary`**

## Functions

### `pure Judge(outsideHostRange: Boolean, deadBoundary: Boolean): RangeJudgment`

One range: Integer is the only whole number and runs as a long
(ADR-0008, ADR-0038), so a literal past it is unrepresentable, and a
representable literal can only make a boundary comparison dead.

**Obligations:** Happy paths 4/4

**Verified behaviors:**

- **Range outcomes** _[verified]_
  - `(false, false)` == RangeJudgment.Accepted
  - `(false, true)` == RangeJudgment.DeadBoundary
  - `(true, false)` == RangeJudgment.Unrepresentable
  - `(true, true)` == RangeJudgment.Unrepresentable

## Trust

No trust entries.

