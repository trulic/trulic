# Module: Examples.FunctionImports

[Source file](../../examples/FunctionImports.trulic)

_Project: `examples`_

**Imports:** [Examples.Shared](Examples.Shared.md) as `Shared` { Clamp, ClampError }

## Rationale

> Demonstrates cross-module function imports and the two call forms
> available after importing: direct call and UFCS (Uniform Function Call
> Syntax), which allows calling a function as if it were a method on its
> first argument.

**Evidence in this build** · source `53be37c1c85a`

- **Build:** passed
- **Examples:** 9 passed ([BoundedValue](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c7565) 5, [BoundedValueQualified](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c75655175616c6966696564) 4)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [8 variants](Examples.FunctionImports.md#/evidence) · 8 detected
- **Trust:** none

## Functions

<a id="/declarations/function/426f756e64656456616c7565"></a>

### `pure BoundedValue`(raw: `Integer`, lo: `Integer`, hi: `Integer`): `Integer`

Restricts a raw integer to a valid range using UFCS syntax.

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Rule:** `raw.Clamp(lo, hi)`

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
- `raw.Clamp(lo, hi) -> lo.Clamp(raw, hi)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1)
- `raw.Clamp(lo, hi) -> raw.Clamp(hi, lo)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1), `Examples.FunctionImports.BoundedValue` ["below range is clamped up", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/1/row/1), `Examples.FunctionImports.BoundedValue` ["crossed bounds are rejected", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/5/row/1), `Examples.FunctionImports.BoundedValue` ["value in range is unchanged", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/3/row/1)

<a id="/declarations/function/426f756e64656456616c75655175616c6966696564"></a>

### `pure BoundedValueQualified`(raw: `Integer`, lo: `Integer`, hi: `Integer`): `Integer`

Same semantics using the qualified call form (module alias prefix).

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Rule:** `Shared.Clamp(raw, lo, hi)`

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
- `Shared.Clamp(raw, lo, hi) -> Shared.Clamp(lo, raw, hi)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1)
- `Shared.Clamp(raw, lo, hi) -> Shared.Clamp(raw, hi, lo)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 3](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/3)

<a id="/evidence"></a>

## Module evidence

**Evidence:** no decision · CC 2

**Mutation:** 8 variants · 8 by rows

## Trust

No trust entries.

