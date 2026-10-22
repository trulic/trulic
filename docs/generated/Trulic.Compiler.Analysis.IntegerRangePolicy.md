# Module: Trulic.Compiler.Analysis.IntegerRangePolicy

## Rationale

> IntegerRangeAnalyzer supplies range facts from the bound operand and the
> literal. This policy refuses a literal the runtime cannot represent and
> retains advisory diagnostics for representable dead constraints.

## Unions

### `RangeJudgment`

- **`Accepted`**
- **`Unrepresentable`**
- **`OutsideOperandRange`**
- **`DeadBoundary`**

## Functions

### `pure Judge(outsideHostRange: Boolean, outsideOperandRange: Boolean, deadBoundary: Boolean): RangeJudgment`

**Obligations:** Happy paths 4/4

**Verified behaviors:**

- **Range outcomes** _[verified]_
  - `(false, false, false)` == RangeJudgment.Accepted
  - `(false, false, true)` == RangeJudgment.DeadBoundary
  - `(false, true, false)` == RangeJudgment.OutsideOperandRange
  - `(false, true, true)` == RangeJudgment.OutsideOperandRange
  - `(true, false, false)` == RangeJudgment.Unrepresentable
  - `(true, false, true)` == RangeJudgment.Unrepresentable
  - `(true, true, false)` == RangeJudgment.Unrepresentable
  - `(true, true, true)` == RangeJudgment.Unrepresentable

## Trust

No trust entries.

