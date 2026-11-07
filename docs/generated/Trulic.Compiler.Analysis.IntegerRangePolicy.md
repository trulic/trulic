# Module: Trulic.Compiler.Analysis.IntegerRangePolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Range outcomes** _[verified]_
  - `(outsideHostRange: false, deadBoundary: false)` == RangeJudgment.Accepted
  - `(outsideHostRange: false, deadBoundary: true)` == RangeJudgment.DeadBoundary
  - `(outsideHostRange: true, deadBoundary: false)` == RangeJudgment.Unrepresentable
  - `(outsideHostRange: true, deadBoundary: true)` == RangeJudgment.Unrepresentable

## Module evidence

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3; mutation: 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

