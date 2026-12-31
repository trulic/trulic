# Module: Trulic.Compiler.Analysis.ComplexityPolicy

[Source file](../../src/Trulic.Compiler/Analysis/ComplexityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> A configured maximum is a source style ceiling for each executable owner.
> Coverage obligations do not depend on this decision.

## Scenarios

- Strict ceiling · `Exceeds` · verified

**Evidence in this build** · source `d4260b6dd816`

- **Build:** passed
- **Examples:** 6 passed ([Exceeds](Trulic.Compiler.Analysis.ComplexityPolicy.md#/declarations/function/45786365656473) 6)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [2 changes](Trulic.Compiler.Analysis.ComplexityPolicy.md#/evidence) · 2 detected
- **Assumptions and limits:** none listed in the trust report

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

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/45786365656473/questions/8868EEA0CD3C9B57AC0C844D010F64F2D160A24017056D8806DB9688B20A9C62"></a>**Should Exceeds return a value when cc is -1?**
  `Exceeds(-1, 6)` returned `false`. Based on ["Strict ceiling", row 1](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/1).
- <a id="/declarations/function/45786365656473/questions/B65A12363125A936C064DD8674C394CB2B58E07FE793ECF18BC41D5E97D2C96C"></a>**What should Exceeds do when cc is 0?**
  `Exceeds(0, 6)` returned `false`. Based on ["Strict ceiling", row 1](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/1).
- <a id="/declarations/function/45786365656473/questions/AC0F3CF3B58E97285E2144F8832DC91EAAE816BABABC7C5F9EF3AC7D15C8F4CF"></a>**What should Exceeds do when cc is 1?**
  `Exceeds(1, 6)` returned `false`. Based on ["Strict ceiling", row 1](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/1).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `(cc: Integer, maximum: Integer) -> (maximum: Integer, cc: Integer)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 1](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/1), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 3](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/3), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 5](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/5)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 2](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/2), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 4](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/4), `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` ["Strict ceiling", row 6](Trulic.Compiler.Analysis.ComplexityPolicy.md#/functions/Exceeds/verify/1/row/6)

## Verification work

- `Trulic.Compiler.Analysis.ComplexityPolicy.Exceeds` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 6, Boundary 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 16. Evaluator calls 16, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

## Trust

No trust entries.

