# Module: Trulic.Verification.NumericEvidencePolicy

[Source file](../../src/Trulic.Verification/NumericEvidencePolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- all model evidence states · `AdmitsModel` · verified
- all absence evidence states · `RequiresUniversalDefinedness` · verified
- encoding allocation boundary · `EncodesDecimalGrid` · verified

**Evidence in this build** · source `d4260b6dd816`

- **Build:** passed
- **Examples:** 18 passed ([AdmitsModel](Trulic.Verification.NumericEvidencePolicy.md#/declarations/function/41646d6974734d6f64656c) 8, [RequiresUniversalDefinedness](Trulic.Verification.NumericEvidencePolicy.md#/declarations/function/5265717569726573556e6976657273616c446566696e65646e657373) 4, [EncodesDecimalGrid](Trulic.Verification.NumericEvidencePolicy.md#/declarations/function/456e636f646573446563696d616c47726964) 6)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [9 changes](Trulic.Verification.NumericEvidencePolicy.md#/evidence) · 7 detected · 2 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/41646d6974734d6f64656c"></a>

### `pure AdmitsModel`(algebraic: `Boolean`, realQuantifier: `Boolean`, completeQuery: `Boolean`): `Boolean`

Concrete Rational evidence requires a complete query and rational assignments.

**Rule:** `!algebraic && !realQuantifier && completeQuery`

**Verified behaviors:**

- **all model evidence states** _[verified]_ — listed examples checked
  - <a id="/functions/AdmitsModel/verify/1/row/1"></a>`(algebraic: false, realQuantifier: false, completeQuery: true)` == true _[verified]_ — returned a value
  - <a id="/functions/AdmitsModel/verify/1/row/2"></a>`(algebraic: true, realQuantifier: false, completeQuery: true)` == false _[verified]_ — returned a value
  - <a id="/functions/AdmitsModel/verify/1/row/3"></a>`(algebraic: false, realQuantifier: true, completeQuery: true)` == false _[verified]_ — returned a value
  - <a id="/functions/AdmitsModel/verify/1/row/4"></a>`(algebraic: true, realQuantifier: true, completeQuery: true)` == false _[verified]_ — returned a value
  - <a id="/functions/AdmitsModel/verify/1/row/5"></a>`(algebraic: false, realQuantifier: false, completeQuery: false)` == false _[verified]_ — returned a value
  - `(algebraic: true, realQuantifier: false, completeQuery: false)` == false _[verified]_ — returned a value
  - <a id="/functions/AdmitsModel/verify/1/row/7"></a>`(algebraic: false, realQuantifier: true, completeQuery: false)` == false _[verified]_ — returned a value
  - `(algebraic: true, realQuantifier: true, completeQuery: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 5 caught by examples · 1 proved equivalent

- `(realQuantifier: Boolean, completeQuery: Boolean) -> (completeQuery: Boolean, realQuantifier: Boolean)` (occurrence 1) caught by `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 1](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/1), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 7](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 2](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/2), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 3](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/3), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 4](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/4), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 5](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 2](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/2), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 3](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/3)
- `!algebraic -> algebraic` (occurrence 1) caught by `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 1](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/1), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 2](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/2)
- `!realQuantifier -> realQuantifier` (occurrence 1) caught by `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 1](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/1), `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` ["all model evidence states", row 3](Trulic.Verification.NumericEvidencePolicy.md#/functions/AdmitsModel/verify/1/row/3)

<a id="/declarations/function/5265717569726573556e6976657273616c446566696e65646e657373"></a>

### `pure RequiresUniversalDefinedness`(unsatisfiable: `Boolean`, hasOperations: `Boolean`): `Boolean`

An absence query must also prove that excluded operational defects cannot occur.

**Rule:** `unsatisfiable && hasOperations`

**Verified behaviors:**

- **all absence evidence states** _[verified]_ — listed examples checked
  - `(unsatisfiable: false, hasOperations: false)` == false _[verified]_ — returned a value
  - <a id="/functions/RequiresUniversalDefinedness/verify/1/row/2"></a>`(unsatisfiable: false, hasOperations: true)` == false _[verified]_ — returned a value
  - <a id="/functions/RequiresUniversalDefinedness/verify/1/row/3"></a>`(unsatisfiable: true, hasOperations: false)` == false _[verified]_ — returned a value
  - `(unsatisfiable: true, hasOperations: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.NumericEvidencePolicy.RequiresUniversalDefinedness` ["all absence evidence states", row 2](Trulic.Verification.NumericEvidencePolicy.md#/functions/RequiresUniversalDefinedness/verify/1/row/2), `Trulic.Verification.NumericEvidencePolicy.RequiresUniversalDefinedness` ["all absence evidence states", row 3](Trulic.Verification.NumericEvidencePolicy.md#/functions/RequiresUniversalDefinedness/verify/1/row/3)

<a id="/declarations/function/456e636f646573446563696d616c47726964"></a>

### `pure EncodesDecimalGrid`(places: `Integer`): `Boolean`

Bounds backend numeral work, not the mathematical value or runtime precision.

**Rule:** `places <= 1024`

**Verified behaviors:**

- **encoding allocation boundary** _[verified]_ — listed examples checked
  - <a id="/functions/EncodesDecimalGrid/verify/1/row/1"></a>`0` == true _[verified]_ — returned a value
  - `28` == true _[verified]_ — returned a value
  - <a id="/functions/EncodesDecimalGrid/verify/1/row/3"></a>`1024` == true _[verified]_ — returned a value
  - `1025` == false _[verified]_ — returned a value
  - `10000000` == false _[verified]_ — returned a value
  - `2147483647` == false _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/456e636f646573446563696d616c47726964/questions/77C81B229A9DF092D319E5CBBED8483CD802426F05710189C356D51E66E28EA0"></a>**Should EncodesDecimalGrid return a value when places is -1?**
  `EncodesDecimalGrid(-1)` returned `true`. Based on ["encoding allocation boundary", row 1](Trulic.Verification.NumericEvidencePolicy.md#/functions/EncodesDecimalGrid/verify/1/row/1).
- <a id="/declarations/function/456e636f646573446563696d616c47726964/questions/80F587200CB6A8D3829C059C7A8D6CFACF3F23A64553E4D5E8C2CB847BB9767B"></a>**What should EncodesDecimalGrid do when places is 1?**
  `EncodesDecimalGrid(1)` returned `true`. Based on ["encoding allocation boundary", row 1](Trulic.Verification.NumericEvidencePolicy.md#/functions/EncodesDecimalGrid/verify/1/row/1).
- <a id="/declarations/function/456e636f646573446563696d616c47726964/questions/62D4C7248EF45A221F68D87ADA9A170E70914FBD25ED6B62B9BACD8CAD50403F"></a>**What should EncodesDecimalGrid do when places is 1023?**
  `EncodesDecimalGrid(1023)` returned `true`. Based on ["encoding allocation boundary", row 1](Trulic.Verification.NumericEvidencePolicy.md#/functions/EncodesDecimalGrid/verify/1/row/1).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `<= -> <` (occurrence 1) caught by `Trulic.Verification.NumericEvidencePolicy.EncodesDecimalGrid` ["encoding allocation boundary", row 3](Trulic.Verification.NumericEvidencePolicy.md#/functions/EncodesDecimalGrid/verify/1/row/3)

## Verification work

- `Trulic.Verification.NumericEvidencePolicy.EncodesDecimalGrid` arguments · routine check · reached the input budget. Distinct inputs 41 of 41, checked 41, excluded 0, lost 0. Evaluator calls 41. Evaluator only. Sources Example 6, Boundary 13, Draw 33. Independent draws 4. Generator 5, seed 42.
- `Trulic.Verification.NumericEvidencePolicy.AdmitsModel` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.NumericEvidencePolicy.RequiresUniversalDefinedness` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 53. Evaluator calls 53, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 3

**Mutation:** 9 changes · 7 caught by examples · 2 proved equivalent

## Trust

No trust entries.

