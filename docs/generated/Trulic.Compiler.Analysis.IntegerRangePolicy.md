# Module: Trulic.Compiler.Analysis.IntegerRangePolicy

[Source file](../../src/Trulic.Compiler/Analysis/IntegerRangePolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> IntegerRangeAnalyzer supplies range facts from the bound operand and the
> literal. This policy refuses a literal the runtime cannot represent and
> retains advisory diagnostics for representable dead constraints.

## Scenarios

- Range outcomes · `Judge` · verified

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 4 passed ([Judge](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/declarations/function/4a75646765) 4)
- **Claims about all inputs:** none
- **Outcomes:** 3 of 3 with passing evidence (3 by examples: [Judge](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/declarations/function/4a75646765) 3)
- **Would we notice a change?** [4 changes](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/evidence) · 4 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/union/52616e67654a7564676d656e74"></a>

### `private union RangeJudgment`

- **`Accepted`**
- **`Unrepresentable`**
- **`DeadBoundary`**

<a id="/declarations/function/4a75646765"></a>

### `private pure Judge`(outsideHostRange: `Boolean`, deadBoundary: `Boolean`): [RangeJudgment](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/declarations/union/52616e67654a7564676d656e74)

One range: Integer is the only whole number and runs as a long
(ADR-0008, ADR-0038), so a literal past it is unrepresentable, and a
representable literal can only make a boundary comparison dead.

**Rule:** decision table

| `outsideHostRange` | `deadBoundary` | result | shown by |
|---|---|---|---|
| `true` | `_` | `RangeJudgment.Unrepresentable` | ["Range outcomes", row 3](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/3), ["Range outcomes", row 4](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/4) |
| `false` | `true` | `RangeJudgment.DeadBoundary` | ["Range outcomes", row 2](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/2) |
| `_` | `_` | `RangeJudgment.Accepted` | ["Range outcomes", row 1](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/1) |

**Verified behaviors:**

- **Range outcomes** _[verified]_ — listed examples checked
  - <a id="/functions/Judge/verify/1/row/1"></a>`(outsideHostRange: false, deadBoundary: false)` == RangeJudgment.Accepted _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/1/row/2"></a>`(outsideHostRange: false, deadBoundary: true)` == RangeJudgment.DeadBoundary _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/1/row/3"></a>`(outsideHostRange: true, deadBoundary: false)` == RangeJudgment.Unrepresentable _[verified]_ — returned a value
  - <a id="/functions/Judge/verify/1/row/4"></a>`(outsideHostRange: true, deadBoundary: true)` == RangeJudgment.Unrepresentable _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 changes · 4 caught by examples

- `(outsideHostRange: Boolean, deadBoundary: Boolean) -> (deadBoundary: Boolean, outsideHostRange: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` ["Range outcomes", row 2](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/2), `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` ["Range outcomes", row 3](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/3)
- `RangeJudgment.Unrepresentable -> RangeJudgment.DeadBoundary` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` ["Range outcomes", row 3](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/3), `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` ["Range outcomes", row 4](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/4)
- `RangeJudgment.DeadBoundary -> RangeJudgment.Accepted` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` ["Range outcomes", row 2](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/2)
- `RangeJudgment.Accepted -> RangeJudgment.Unrepresentable` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` ["Range outcomes", row 1](Trulic.Compiler.Analysis.IntegerRangePolicy.md#/functions/Judge/verify/1/row/1)

## Verification work

- `Trulic.Compiler.Analysis.IntegerRangePolicy.Judge` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 1, failures 0, unresolved 0.
- Inputs from the budget 4. Evaluator calls 4, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 changes · 4 caught by examples

## Trust

No trust entries.

