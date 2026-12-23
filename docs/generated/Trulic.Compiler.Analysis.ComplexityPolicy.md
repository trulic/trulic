# Module: Trulic.Compiler.Analysis.ComplexityPolicy

[Source file](../../src/Trulic.Compiler/Analysis/ComplexityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> A configured maximum is a source style ceiling for each executable owner.
> Coverage obligations do not depend on this decision.

## Scenarios

- Strict ceiling · `Exceeds` · verified

**Evidence in this build** · source `354a68acfc24`

- **Build:** passed
- **Examples:** 6 passed ([Exceeds](Trulic.Compiler.Analysis.ComplexityPolicy.md#/declarations/function/45786365656473) 6)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [2 variants](Trulic.Compiler.Analysis.ComplexityPolicy.md#/evidence) · 2 detected
- **Trust:** none

## Verification work

- `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` arguments · routine check · reached the input budget. Distinct inputs 144 of 144, checked 144, excluded 0, lost 0. Evaluator calls 144. Evaluator only. Sources Example 6, Boundary 13, Draw 126. Independent draws 14. Generator 3, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 144. Evaluator calls 144, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

## Functions

<a id="/declarations/function/45786365656473"></a>

### `pure Exceeds`(cc: `Integer`, maximum: `Integer`): `Boolean`

**Rule:** `cc > maximum`

**Verified behaviors:**

- **Strict ceiling** _[verified]_ — listed examples checked
  - <a id="/functions/Exceeds/verify/1/row/1"></a>`(cc: 5, maximum: 6)` == false _[verified]_ — returned a value
  - <a id="/functions/Exceeds/verify/1/row/2"></a>`(cc: 6, maximum: 6)` == false _[verified]_ — returned a value
  - <a id="/functions/Exceeds/verify/1/row/3"></a>`(cc: 7, maximum: 6)` == true _[verified]_ — returned a value
  - <a id="/functions/Exceeds/verify/1/row/4"></a>`(cc: 1, maximum: 1)` == false _[verified]_ — returned a value
  - <a id="/functions/Exceeds/verify/1/row/5"></a>`(cc: 2, maximum: 1)` == true _[verified]_ — returned a value
  - <a id="/functions/Exceeds/verify/1/row/6"></a>`(cc: 2147483647, maximum: 2147483647)` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

- `(cc: Integer, maximum: Integer) -> (maximum: Integer, cc: Integer)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 1](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/1), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 3](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/3), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 5](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/5)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 2](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/2), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 4](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/4), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 6](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/6)

<a id="/evidence"></a>

## Module evidence

**Evidence:** no decision · CC 1

**Mutation:** 2 variants · 2 by rows

## Trust

No trust entries.

