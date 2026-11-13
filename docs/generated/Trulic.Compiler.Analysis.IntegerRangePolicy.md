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

**Verified behaviors:**

- **Range outcomes** _[verified]_
  - `(outsideHostRange: false, deadBoundary: false)` == RangeJudgment.Accepted
  - `(outsideHostRange: false, deadBoundary: true)` == RangeJudgment.DeadBoundary
  - `(outsideHostRange: true, deadBoundary: false)` == RangeJudgment.Unrepresentable
  - `(outsideHostRange: true, deadBoundary: true)` == RangeJudgment.Unrepresentable

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 variants · 4 by rows

## Module evidence

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 variants · 4 by rows

## Trust

No trust entries.

