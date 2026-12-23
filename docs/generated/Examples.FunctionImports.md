# Module: Examples.FunctionImports

[Source file](../../examples/FunctionImports.trulic)

_Project: `examples`_

**Imports:** [Examples.Shared](Examples.Shared.md) as `Shared` { Clamp, ClampError }

## Rationale

> The import makes Clamp available by name. Shared.Clamp identifies the
> module that declares the same function.

## Scenarios

- below range is clamped up · `BoundedValue` · verified
- above range is clamped down · `BoundedValue` · verified
- value in range is unchanged · `BoundedValue` · verified
- equal bounds give that bound · `BoundedValue` · verified
- crossed bounds are rejected · `BoundedValue` · verified
- qualified call below range · `BoundedValueQualified` · verified
- qualified call above range · `BoundedValueQualified` · verified

**Evidence in this build** · source `354a68acfc24`

- **Build:** passed
- **Examples:** 9 passed ([BoundedValue](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c7565) 5, [BoundedValueQualified](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c75655175616c6966696564) 4)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [8 variants](Examples.FunctionImports.md#/evidence) · 8 detected
- **Trust:** none

## Verification work

- `Examples.FunctionImports.BoundedValue` arguments · routine check · reached the input budget. Distinct inputs 48 of 48, checked 48, excluded 0, lost 0. Evaluator calls 48. Evaluator only. Sources Example 5, Boundary 19, Draw 25. Independent draws 4. Generator 3, seed 42.
- `Examples.FunctionImports.BoundedValueQualified` arguments · routine check · reached the input budget. Distinct inputs 48 of 48, checked 48, excluded 0, lost 0. Evaluator calls 48. Evaluator only. Sources Example 4, Boundary 19, Draw 26. Independent draws 4. Generator 3, seed 42.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 96. Evaluator calls 96, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

## Functions

<a id="/declarations/function/426f756e64656456616c7565"></a>

### `pure BoundedValue`(raw: `Integer`, lo: `Integer`, hi: `Integer`): `Integer`

Restricts a raw integer to a valid range.

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Rule:** `Clamp(raw, lo, hi)`

**Calls:** [Examples.Shared.Clamp](Examples.Shared.md#/declarations/function/436c616d70)

**Verified behaviors:**

- **below range is clamped up** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValue/verify/1/row/1"></a>`(raw: 0, lo: 10, hi: 100)` == 10 _[verified]_ — returned a value
- **above range is clamped down** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValue/verify/2/row/1"></a>`(raw: 200, lo: 0, hi: 100)` == 100 _[verified]_ — returned a value
- **value in range is unchanged** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValue/verify/3/row/1"></a>`(raw: 50, lo: 0, hi: 100)` == 50 _[verified]_ — returned a value
- **equal bounds give that bound** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValue/verify/4/row/1"></a>`(raw: 0, lo: 0, hi: 0)` == 0 _[verified]_ — returned a value
- **crossed bounds are rejected** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValue/verify/5/row/1"></a>`(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed _[verified]_ — rejected

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

- `(raw: Integer, lo: Integer) -> (lo: Integer, raw: Integer)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1)
- `(lo: Integer, hi: Integer) -> (hi: Integer, lo: Integer)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1), `Examples.FunctionImports.BoundedValue` ["below range is clamped up", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/1/row/1), `Examples.FunctionImports.BoundedValue` ["crossed bounds are rejected", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/5/row/1), `Examples.FunctionImports.BoundedValue` ["value in range is unchanged", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/3/row/1)
- `Clamp(raw, lo, hi) -> Clamp(lo, raw, hi)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1)
- `Clamp(raw, lo, hi) -> Clamp(raw, hi, lo)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1), `Examples.FunctionImports.BoundedValue` ["below range is clamped up", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/1/row/1), `Examples.FunctionImports.BoundedValue` ["crossed bounds are rejected", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/5/row/1), `Examples.FunctionImports.BoundedValue` ["value in range is unchanged", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/3/row/1)

<a id="/declarations/function/426f756e64656456616c75655175616c6966696564"></a>

### `pure BoundedValueQualified`(raw: `Integer`, lo: `Integer`, hi: `Integer`): `Integer`

Same semantics using the qualified call form (module alias prefix).

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Rule:** `Shared.Clamp(raw, max: hi, min: lo)`

**Calls:** [Examples.Shared.Clamp](Examples.Shared.md#/declarations/function/436c616d70)

**Verified behaviors:**

- **qualified call below range** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValueQualified/verify/1/row/1"></a>`(raw: 0, lo: 10, hi: 100)` == 10 _[verified]_ — returned a value
  - <a id="/functions/BoundedValueQualified/verify/1/row/2"></a>`(raw: 0, lo: 0, hi: 0)` == 0 _[verified]_ — returned a value
  - <a id="/functions/BoundedValueQualified/verify/1/row/3"></a>`(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed _[verified]_ — rejected
- **qualified call above range** _[verified]_ — listed examples checked
  - <a id="/functions/BoundedValueQualified/verify/2/row/1"></a>`(raw: 200, lo: 0, hi: 100)` == 100 _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

- `(raw: Integer, lo: Integer) -> (lo: Integer, raw: Integer)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1)
- `(lo: Integer, hi: Integer) -> (hi: Integer, lo: Integer)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 3](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/3)
- `Shared.Clamp(raw, max: hi, min: lo) -> Shared.Clamp(lo, max: hi, min: raw)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1)
- `Shared.Clamp(raw, max: hi, min: lo) -> Shared.Clamp(raw, max: lo, min: hi)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 3](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/3)

<a id="/evidence"></a>

## Module evidence

**Evidence:** no decision · CC 2

**Mutation:** 8 variants · 8 by rows

## Trust

No trust entries.

